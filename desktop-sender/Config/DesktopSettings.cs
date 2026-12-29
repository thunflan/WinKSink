using System.Text.Json;
using LumaDesk.Security;

namespace LumaDesk.Desktop.Config;

public sealed record QualityPreset(string Label, string Bitrate, int ScalePercent);

public sealed class DesktopSettings
{
    public static readonly QualityPreset[] QualityPresets =
    [
        new("Baixa", "6M", 75),
        new("Média", "10M", 85),
        new("Alta", "14M", 100),
        new("Ultra", "20M", 100)
    ];

    public string LastIp { get; set; } = "";
    public int Port { get; set; } = 47989;
    public bool AutoConnect { get; set; } = true;
    public int QualityIndex { get; set; } = 2;
    public int Fps { get; set; } = 60;
    public int LatencyMode { get; set; } = 0;
    public int TransportMode { get; set; } = 0; // 0=Auto, 1=UDP+FEC, 2=TCP
    public string Codec { get; set; } = "h264";
    public bool InputEnabled { get; set; } = true;
    public string Language { get; set; } = "auto";
    public string ClientId { get; set; } = "";
    public Dictionary<string, string> TrustedTablets { get; set; } = new();

    public QualityPreset CurrentPreset =>
        QualityPresets[Math.Clamp(QualityIndex, 0, QualityPresets.Length - 1)];

    private static string ResolveSettingsPath()
    {
        try
        {
            var baseDir = OperatingSystem.IsMacOS()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "LumaDesk")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LumaDesk");
            Directory.CreateDirectory(baseDir);
            return Path.Combine(baseDir, "settings.json");
        }
        catch
        {
            return Path.Combine(AppContext.BaseDirectory, "settings.json");
        }
    }

    public static DesktopSettings Load()
    {
        var result = new DesktopSettings();
        try
        {
            var path = ResolveSettingsPath();
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(path));
                if (loaded != null)
                {
                    loaded.QualityIndex = Math.Clamp(loaded.QualityIndex, 0, QualityPresets.Length - 1);
                    loaded.LatencyMode = Math.Clamp(loaded.LatencyMode, 0, 2);
                    loaded.TransportMode = Math.Clamp(loaded.TransportMode, 0, 2);
                    loaded.Codec = string.Equals(loaded.Codec, "hevc", StringComparison.OrdinalIgnoreCase) ? "hevc" : "h264";
                    loaded.Port = Math.Clamp(loaded.Port, 1, 65534);
                    loaded.TrustedTablets ??= new Dictionary<string, string>();
                    result = loaded;
                }
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(result.ClientId) || result.ClientId.Length < 8)
        {
            result.ClientId = LumaAuth.GenerateRandomHex(8);
            result.Save();
        }
        return result;
    }

    public void Save()
    {
        try
        {
            var path = ResolveSettingsPath();
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch { }
    }
}
