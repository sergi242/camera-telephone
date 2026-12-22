using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CameraTelephone;

public sealed record Hello(
    [property: JsonPropertyName("v")] int Version,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("os")] string Os,
    [property: JsonPropertyName("nonce")] string Nonce);

public sealed record PhoneState(
    [property: JsonPropertyName("facing")] string Facing,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("torch")] bool Torch,
    [property: JsonPropertyName("hasTorch")] bool HasTorch);

public sealed class LinkException(string message, bool fatal) : Exception(message)
{
    /// <summary>Vrai si réessayer sans l'utilisateur ne sert à rien (code refusé…).</summary>
    public bool Fatal { get; } = fatal;
}

/// <summary>Une liaison avec le téléphone. Voir PROTOCOLE.md.</summary>
public sealed class PhoneLink(Stream stream)
{
    public const int Port = 4848;
    private const int MaxMessage = 8 * 1024 * 1024;
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(8);
    private readonly SemaphoreSlim _sending = new(1, 1);

    public event Action<byte[], int>? Frame;
    public event Action<PhoneState>? State;

    /// <param name="askCode">Reçoit le téléphone et « le code enregistré a été refusé ».</param>
    public async Task RunAsync(Func<Hello, string?> getCode, string pcName, Action<Hello> ready, CancellationToken ct)
    {
        var hello = await ReadHelloAsync(stream, ct);
        var code = getCode(hello) ?? throw new LinkException("Connexion annulée.", true);
        var mac = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(hello.Nonce))).ToLowerInvariant();
        await SendAsync(2, JsonSerializer.SerializeToUtf8Bytes(new { mac, name = pcName }), ct);

        var (type, body) = await ReadAsync(stream, ct);
        if (type != 3) throw new LinkException("Réponse inattendue du téléphone.", true);
        using (var result = JsonDocument.Parse(body))
        {
            if (!result.RootElement.GetProperty("ok").GetBoolean())
            {
                var locked = result.RootElement.TryGetProperty("error", out var e) && e.GetString() == "locked";
                throw new LinkException(locked
                    ? "Trop d'essais : attendez 30 secondes."
                    : "Code refusé par le téléphone.", true);
            }
        }
        ready(hello);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ping = PingAsync(linked.Token);
        try
        {
            while (true)
            {
                (type, body) = await ReadAsync(stream, ct);
                if (type == 4 && body.Length > 1) Frame?.Invoke(body[1..], body[0] & 3);
                else if (type == 6 && JsonSerializer.Deserialize<PhoneState>(body) is { } state) State?.Invoke(state);
            }
        }
        finally
        {
            linked.Cancel();
            await ping;
        }
    }

    public async Task ControlAsync(object change, CancellationToken ct = default) =>
        await SendAsync(5, JsonSerializer.SerializeToUtf8Bytes(change), ct);

    private async Task PingAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(2000, ct);
                await SendAsync(7, [], ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private async Task SendAsync(byte type, byte[] body, CancellationToken ct)
    {
        var message = new byte[5 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(message, body.Length + 1);
        message[4] = type;
        body.CopyTo(message, 5);
        await _sending.WaitAsync(ct);
        try { await stream.WriteAsync(message, ct); }
        finally { _sending.Release(); }
    }

    public static async Task<Hello> ReadHelloAsync(Stream stream, CancellationToken ct)
    {
        var (type, body) = await ReadAsync(stream, ct);
        var hello = type == 1 ? JsonSerializer.Deserialize<Hello>(body) : null;
        if (hello?.Id is null || hello.Nonce is null) throw new LinkException("Cet appareil n'est pas Caméra Téléphone.", true);
        if (hello.Version != 1) throw new LinkException("Mettez à jour l'app du téléphone et celle du PC.", true);
        return hello;
    }

    private static async Task<(byte Type, byte[] Body)> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Silence);
        try
        {
            var head = new byte[5];
            await stream.ReadExactlyAsync(head, timeout.Token);
            var length = BinaryPrimitives.ReadInt32BigEndian(head);
            if (length is < 1 or > MaxMessage) throw new LinkException("Données illisibles reçues du téléphone.", true);
            var body = new byte[length - 1];
            await stream.ReadExactlyAsync(body, timeout.Token);
            return (head[4], body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Le téléphone ne répond plus.");
        }
        catch (JsonException) { throw new LinkException("Données illisibles reçues du téléphone.", true); }
    }
}
