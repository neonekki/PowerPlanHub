using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerPlanHub.Services;

/// <summary>
/// Tiny synchronous preferences file. No file watchers, timers, or background work:
/// it is read once at startup and written once at shutdown.
/// </summary>
public sealed class AppSettings
{
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 840;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Maximized { get; set; }
    public string? LastPlanGuid { get; set; }
    public int FilterMode { get; set; } = 1; // SettingFilterMode.VisibleOnly

    [JsonIgnore]
    public bool HasPosition => Left.HasValue && Top.HasValue;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PowerPlanHub", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path)) return new AppSettings();

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
            if (settings.FilterMode is < 0 or > 3) settings.FilterMode = 1;
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Preferences are optional; never let a failed save break shutdown.
        }
    }
}
