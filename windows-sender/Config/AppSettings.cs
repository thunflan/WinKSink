using System.Text.Json;

namespace LumaDesk.Config;

public sealed record QualityPreset(string Label, string Bitrate, int ScalePercent);

public sealed class AppSettings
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
    public bool MinimizeToTray { get; set; } = false;
    public int QualityIndex { get; set; } = 2; // Alta (14M / 100%)
    public int Fps { get; set; } = 60;
    public int LatencyMode { get; set; } = 0; // 0=Zero (Direto), 1=Equilibrado (Choreographer), 2=Estável
    public int EngineMode { get; set; } = 0; // 0=Nativo DXGI+HW (Estilo Sunshine), 1=FFmpeg
    public int TransportMode { get; set; } = 0; // 0=Auto (USB->TCP, Wi-Fi->UDP+FEC), 1=UDP+FEC, 2=TCP
    public string Codec { get; set; } = "h264"; // "h264" ou "hevc"
    public int CaptureMode { get; set; } = 0; // 0=Auto, 1=DXGI, 2=GDI
    public int EncoderChoice { get; set; } = 0; // 0=Auto, 1=NVENC, 2=QSV, 3=AMF, 4=CPU
    public bool AudioEnabled { get; set; } = false;
    public string AudioDeviceId { get; set; } = ""; // "" = saída padrão do Windows
    public bool InputEnabled { get; set; } = true;
    public bool AutoTouchKeyboard { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public string Language { get; set; } = "auto";
    public string ClientId { get; set; } = "";
    public Dictionary<string, string> TrustedTablets { get; set; } = new();

    public QualityPreset CurrentPreset =>
        QualityPresets[Math.Clamp(QualityIndex, 0, QualityPresets.Length - 1)];

    private static string ResolveSettingsPath()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var dir = Path.Combine(localAppData, "LumaDesk");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }
        catch { }
        return Path.Combine(AppContext.BaseDirectory, "settings.json");
    }

    public static AppSettings Load()
    {
        AppSettings result = new();
        try
        {
            var path = ResolveSettingsPath();
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    loaded.QualityIndex = Math.Clamp(loaded.QualityIndex, 0, QualityPresets.Length - 1);
                    loaded.LatencyMode = Math.Clamp(loaded.LatencyMode, 0, 2);
                    loaded.EngineMode = Math.Clamp(loaded.EngineMode, 0, 1);
                    loaded.Codec = string.Equals(loaded.Codec, "hevc", StringComparison.OrdinalIgnoreCase) ? "hevc" : "h264";
                    if (loaded.Port == 9000) loaded.Port = 47989; // migração automática para padrão Sunshine
                    loaded.Port = Math.Clamp(loaded.Port, 1, 65534);
                    loaded.TrustedTablets ??= new Dictionary<string, string>();
                    result = loaded;
                }
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(result.ClientId) || result.ClientId.Length < 8)
        {
            result.ClientId = LumaDesk.Security.LumaAuth.GenerateRandomHex(8);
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
