using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioMix;

/// <summary>
/// Alle Einstellungen der Anwendung. Werden als JSON unter
/// %AppData%\AudioMix\settings.json gespeichert.
/// </summary>
public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;

    public string? DeviceAId { get; set; }
    public string? DeviceAName { get; set; }   // nur zur Anzeige, falls das Gerät gerade nicht verbunden ist
    public string? DeviceBId { get; set; }
    public string? DeviceBName { get; set; }

    /// <summary>
    /// Upper limit for the minimum volumes. Anything above would leave (almost) no room
    /// for the mix to move in, and a hand-edited settings.json can't break the maths this way.
    /// </summary>
    public const int MaxMinVolumePercent = 90;

    private int _minVolumeAPercent;
    private int _minVolumeBPercent;

    /// <summary>Lowest volume (in %) device 1 can be turned down to. 0 = no limit.</summary>
    public int MinVolumeAPercent
    {
        get => _minVolumeAPercent;
        set => _minVolumeAPercent = Math.Clamp(value, 0, MaxMinVolumePercent);
    }

    /// <summary>Lowest volume (in %) device 2 can be turned down to. 0 = no limit.</summary>
    public int MinVolumeBPercent
    {
        get => _minVolumeBPercent;
        set => _minVolumeBPercent = Math.Clamp(value, 0, MaxMinVolumePercent);
    }

    /// <summary>Switches the minimum volume of device 1 on or off (the value is kept while off).</summary>
    public bool MinVolumeAEnabled { get; set; }

    /// <summary>Switches the minimum volume of device 2 on or off (the value is kept while off).</summary>
    public bool MinVolumeBEnabled { get; set; }

    /// <summary>The minimum that is really applied to device 1: the value if enabled, otherwise 0 (no limit).</summary>
    [JsonIgnore] public int EffectiveMinVolumeAPercent => MinVolumeAEnabled ? MinVolumeAPercent : 0;

    /// <summary>The minimum that is really applied to device 2: the value if enabled, otherwise 0 (no limit).</summary>
    [JsonIgnore] public int EffectiveMinVolumeBPercent => MinVolumeBEnabled ? MinVolumeBPercent : 0;

    public bool SyncMute { get; set; } = true;
    public bool StartWithWindows { get; set; }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AudioMix", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Datei defekt oder nicht lesbar -> mit Standardwerten starten
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

            // Erst in eine Temp-Datei schreiben und dann ersetzen, damit die Datei nie halb geschrieben ist.
            string tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Speichern ist nicht kritisch für die Funktion – im Zweifel einfach weiterlaufen.
        }
    }
}