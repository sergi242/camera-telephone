using System.IO;
using System.Text.Json;

namespace CameraTelephone;

public sealed class Settings
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraTelephone");
    private static readonly string FilePath = Path.Combine(Folder, "reglages.json");

    /// <summary>Code de chaque téléphone déjà associé, par identifiant.</summary>
    public Dictionary<string, string> Codes { get; set; } = [];
    public string LastAddress { get; set; } = "";
    public int Height { get; set; } = 720;
    public bool Fill { get; set; }
    public bool Mirror { get; set; }

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Réglages non enregistrés : " + e.Message); }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                var path = Path.Combine(Settings.Folder, "journal.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:s} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
