using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CameraTelephone;

/// <summary>Un moyen de joindre un téléphone.</summary>
public abstract record Target(string Label)
{
    public abstract Task<Stream> OpenAsync(CancellationToken ct);

    protected static async Task<Stream> ConnectAsync(string host, int port, int milliseconds, CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(milliseconds);
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            return client.GetStream(); // fermer le flux ferme aussi la prise
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new IOException("Téléphone injoignable.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public override string ToString() => Label;
}

public sealed record WifiTarget(string Label, string Address) : Target(Label)
{
    public override Task<Stream> OpenAsync(CancellationToken ct) => ConnectAsync(Address, PhoneLink.Port, 4000, ct);
    public override string ToString() => Label;

    /// <summary>Cherche l'app sur le réseau local, à la demande de l'utilisateur seulement.</summary>
    public static async Task<List<Target>> ScanAsync(CancellationToken ct)
    {
        var mine = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a))
            .ToList();
        using var slots = new SemaphoreSlim(64);
        var tries = mine.Select(a => a.GetAddressBytes())
            .SelectMany(b => Enumerable.Range(1, 254).Where(i => i != b[3]).Select(i => $"{b[0]}.{b[1]}.{b[2]}.{i}"))
            .Distinct()
            .Select(async address =>
            {
                await slots.WaitAsync(ct);
                try
                {
                    await using var stream = await ConnectAsync(address, PhoneLink.Port, 900, ct);
                    var hello = await PhoneLink.ReadHelloAsync(stream, ct);
                    return (Target)new WifiTarget($"{hello.Name} (Wi-Fi, {address})", address);
                }
                catch (Exception e) when (e is IOException or SocketException or LinkException) { return null; }
                finally { slots.Release(); }
            });
        return (await Task.WhenAll(tries)).OfType<Target>().ToList();
    }

    private static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168);
    }
}

public sealed record AndroidUsbTarget(string Label, string Serial) : Target(Label)
{
    private static readonly string OwnAdb = Path.Combine(Settings.Folder, "platform-tools", "adb.exe");
    private const string DownloadUrl = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";

    public override string ToString() => Label;

    public override async Task<Stream> OpenAsync(CancellationToken ct)
    {
        var port = (await AdbAsync(ct, "-s", Serial, "forward", "tcp:0", $"tcp:{PhoneLink.Port}")).Trim();
        if (!int.TryParse(port, out var number)) throw new IOException("adb n'a pas ouvert la liaison USB.");
        try { return await ConnectAsync("127.0.0.1", number, 4000, ct); }
        finally
        {
            // La liaison ouverte survit au retrait de la règle.
            try { await AdbAsync(ct, "-s", Serial, "forward", "--remove", $"tcp:{number}"); }
            catch (IOException) { }
        }
    }

    public static string? FindAdb()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Append(Path.Combine(local, "Android", "Sdk", "platform-tools"));
        return folders.Where(f => f.Length > 0).Select(f => Path.Combine(f.Trim('"'), "adb.exe"))
            .Prepend(OwnAdb).FirstOrDefault(File.Exists);
    }

    /// <summary>Installe l'outil USB officiel de Google, sans droits administrateur.</summary>
    public static async Task DownloadAdbAsync()
    {
        using var http = new HttpClient();
        var bytes = await http.GetByteArrayAsync(DownloadUrl);
        Directory.CreateDirectory(Settings.Folder);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        zip.ExtractToDirectory(Settings.Folder, overwriteFiles: true);
    }

    public static async Task<(List<Target> Found, string? Hint)> ListAsync(CancellationToken ct)
    {
        if (FindAdb() is null) return ([], null);
        var found = new List<Target>();
        string? hint = null;
        foreach (var line in (await AdbAsync(ct, "devices", "-l")).Split('\n').Skip(1))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2) continue;
            if (parts[1] == "unauthorized") hint = "Acceptez le débogage USB sur le téléphone Android.";
            if (parts[1] != "device") continue;
            var model = parts.FirstOrDefault(p => p.StartsWith("model:"))?[6..].Replace('_', ' ') ?? "Android";
            found.Add(new AndroidUsbTarget($"{model} (câble USB)", parts[0]));
        }
        return (found, hint);
    }

    private static async Task<string> AdbAsync(CancellationToken ct, params string[] arguments)
    {
        var info = new ProcessStartInfo(FindAdb() ?? throw new IOException("adb est introuvable."))
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(15000);
        try
        {
            // Le serveur adb garde les tuyaux ouverts : attendre la fin du client, pas la fin du flux.
            var output = new StringBuilder();
            var errors = new StringBuilder();
            process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { lock (errors) errors.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            while (!process.HasExited) await Task.Delay(20, timeout.Token);
            await Task.Delay(50, timeout.Token);
            if (process.ExitCode != 0) lock (errors) throw new IOException("adb : " + errors.ToString().Trim());
            lock (output) return output.ToString();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill();
            throw new IOException("adb ne répond pas.");
        }
    }
}

/// <summary>iPhone par câble, via le service USB installé avec iTunes ou « Appareils Apple ».</summary>
public sealed record IPhoneUsbTarget(string Label, int DeviceId) : Target(Label)
{
    private const int MuxPort = 27015;
    public override string ToString() => Label;

    public override async Task<Stream> OpenAsync(CancellationToken ct)
    {
        var stream = await ConnectAsync("127.0.0.1", MuxPort, 2000, ct);
        try
        {
            // usbmuxd attend le port en ordre réseau, rangé dans un entier normal.
            var port = BinaryPrimitives.ReverseEndianness((ushort)PhoneLink.Port);
            var reply = await RequestAsync(stream, ct, ("MessageType", "Connect"), ("DeviceID", DeviceId), ("PortNumber", (int)port));
            if (Value(reply, "Number")?.Value != "0") throw new IOException("Ouvrez Caméra Téléphone sur l'iPhone.");
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    public static async Task<List<Target>> ListAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = await ConnectAsync("127.0.0.1", MuxPort, 1000, ct);
            var reply = await RequestAsync(stream, ct, ("MessageType", "ListDevices"));
            var devices = Value(reply, "DeviceList")?.Elements("dict") ?? [];
            return devices
                .Where(d => Value(Value(d, "Properties"), "ConnectionType")?.Value == "USB")
                .Select(d => (Target)new IPhoneUsbTarget("iPhone (câble USB)", int.Parse(Value(d, "DeviceID")!.Value)))
                .ToList();
        }
        catch (Exception e) when (e is IOException or SocketException or XmlException) { return []; }
    }

    private static XElement? Value(XElement? dict, string key) =>
        dict?.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();

    private static async Task<XElement> RequestAsync(Stream stream, CancellationToken ct, params (string Key, object Value)[] fields)
    {
        var dict = new XElement("dict", fields.Append(("ProgName", "CameraTelephone")).Append(("ClientVersionString", "1"))
            .SelectMany(f => new[] { new XElement("key", f.Item1), new XElement(f.Item2 is int ? "integer" : "string", f.Item2) }));
        var body = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + new XElement("plist", new XAttribute("version", "1.0"), dict));
        var message = new byte[16 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, message.Length);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), 1);  // version plist
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(8), 8);  // message plist
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(12), 1);
        body.CopyTo(message, 16);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(5000);
        try
        {
            await stream.WriteAsync(message, timeout.Token);
            var head = new byte[16];
            await stream.ReadExactlyAsync(head, timeout.Token);
            var length = BinaryPrimitives.ReadInt32LittleEndian(head) - 16;
            if (length is < 0 or > 1_000_000) throw new IOException("Réponse illisible du service USB Apple.");
            var reply = new byte[length];
            await stream.ReadExactlyAsync(reply, timeout.Token);
            using var reader = XmlReader.Create(new MemoryStream(reply),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return XDocument.Load(reader).Root?.Element("dict") ?? throw new IOException("Réponse vide du service USB Apple.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Le service USB Apple ne répond pas.");
        }
    }
}
