using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lux;

/// <summary>Gemerkte Helligkeit samt Skala des Monitors; nicht jeder zählt bis 100.</summary>
sealed record SavedBrightness(int Value, int Max);

/// <summary>Einstellungen in %LOCALAPPDATA%\Lux\settings.json.</summary>
sealed class Settings
{
    /// <summary>Datenordner. Nur die Tests setzen ihn um, bevor etwas geladen wird.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lux");
    static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Alle Monitore bewegen sich zusammen.</summary>
    public bool Together { get; set; }

    /// <summary>Einmal am Tag bei GitHub nachsehen, ob es eine neue Version gibt.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    public string? LatestVersion { get; set; }

    /// <summary>Zuletzt bekannte Helligkeit pro Monitor, falls einer beim nächsten Mal das Lesen verweigert.</summary>
    public Dictionary<string, SavedBrightness> Monitors { get; set; } = [];

    /// <summary>Bis Version 0.2: nur der Wert, ohne Skala. Wird beim Laden übernommen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? LastBrightness { get; set; }

    /// <summary>Gemerkte Helligkeit eines Monitors, null wenn es keine brauchbare gibt.</summary>
    public SavedBrightness? For(Monitor monitor) =>
        Monitors.GetValueOrDefault(monitor.Key) is { Max: > 0 } saved ? saved : null;

    /// <summary>Übernimmt die bekannten Werte; true, wenn sich etwas geändert hat.</summary>
    public bool Remember(IEnumerable<Monitor> monitors)
    {
        bool changed = false;
        foreach (var monitor in monitors)
        {
            if (monitor.Brightness is not int value)
                continue;
            var current = new SavedBrightness(value, monitor.Max);
            changed |= Monitors.GetValueOrDefault(monitor.Key) != current;
            Monitors[monitor.Key] = current;
        }
        return changed;
    }

    public static Settings Load()
    {
        try
        {
            var settings = File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new();
            settings.Monitors ??= [];
            foreach (var (name, value) in settings.LastBrightness ?? [])
                settings.Monitors.TryAdd(name, new SavedBrightness(value, 100));
            settings.LastBrightness = null;
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save() => DataFile.TryWrite(FilePath, JsonSerializer.Serialize(this));
}

/// <summary>Schreibt Datendateien so, dass ein Absturz mittendrin die alte Fassung heil lässt.</summary>
static class DataFile
{
    static readonly Lock writing = new();

    /// <summary>Schreibt erst eine Nebendatei und tauscht sie dann aus; false, wenn das nicht geht.</summary>
    public static bool TryWrite(string path, string text)
    {
        try
        {
            lock (writing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(Encoding.UTF8.GetBytes(text));
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nur eine Bequemlichkeit; ohne Datei startet LUX mit getrennten Reglern und ohne gemerkte Werte.
            return false;
        }
    }
}
