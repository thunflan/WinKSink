using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using LumaDesk.Display;

namespace LumaDesk.Streaming;

/// <summary>
/// Controlador integrado do motor Sunshine (portátil) para comparação lado a lado com o motor
/// nativo DXGI+HW do LumaDesk.
/// - Procura sunshine.exe local, em %LocalAppData%\LumaDesk\sunshine ou em %ProgramFiles%\Sunshine.
/// - Permite baixar o ZIP portátil oficial do LizardByte/Sunshine (GitHub Releases) com 1 clique.
/// - Configura output_name para o monitor selecionado e expõe a WebUI de pareamento (https://localhost:47990).
/// </summary>
public sealed class SunshineHostController : IDisposable
{
    private readonly object _lock = new();
    private Process? _proc;
    private static readonly HttpClient Http = CreateHttpClient();

    public bool IsRunning
    {
        get
        {
            lock (_lock) return _proc is { HasExited: false };
        }
    }

    public event Action<string>? LogLine;
    public event Action<bool, string>? StateChanged;

    public static string LocalSunshineDir =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } lad
                ? Path.Combine(lad, "LumaDesk")
                : AppContext.BaseDirectory,
            "sunshine");

    public static string? FindSunshineExe()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "sunshine", "sunshine.exe"),
            Path.Combine(AppContext.BaseDirectory, "sunshine.exe"),
            Path.Combine(LocalSunshineDir, "sunshine.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sunshine", "sunshine.exe")
        ];
        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        // Busca recursiva rasa dentro de LocalSunshineDir (caso o ZIP crie subpasta Sunshine/)
        if (Directory.Exists(LocalSunshineDir))
        {
            try
            {
                var found = Directory.GetFiles(LocalSunshineDir, "sunshine.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null) return found;
            }
            catch { }
        }
        return null;
    }

    public async Task<bool> StartOrDownloadAsync(MonitorTarget? monitor, CancellationToken token)
    {
        if (IsRunning) return true;

        var exe = FindSunshineExe();
        if (exe == null)
        {
            Log("[Sunshine] sunshine.exe não encontrado. Baixando versão portátil oficial (LizardByte/Sunshine)...");
            StateChanged?.Invoke(false, "Baixando Sunshine portátil do GitHub...");
            exe = await DownloadPortableAsync(token);
            if (exe == null)
            {
                StateChanged?.Invoke(false, "Falha ao baixar Sunshine portátil");
                return false;
            }
        }

        try
        {
            var exeDir = Path.GetDirectoryName(exe)!;
            var confPath = Path.Combine(LocalSunshineDir, "sunshine.conf");
            Directory.CreateDirectory(LocalSunshineDir);
            WriteLowLatencyConfig(confPath, monitor);

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"\"{confPath}\"",
                WorkingDirectory = exeDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var proc = Process.Start(psi);
            if (proc == null)
            {
                Log("[Sunshine] Não foi possível iniciar sunshine.exe.");
                StateChanged?.Invoke(false, "Erro ao iniciar Sunshine");
                return false;
            }

            lock (_lock) _proc = proc;
            Log($"[Sunshine] Iniciado ({exe}). Abra https://localhost:47990 para parear o Moonlight no tablet.");
            StateChanged?.Invoke(true, "Sunshine ativo • Pareie no Moonlight (https://localhost:47990)");

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!proc.HasExited)
                    {
                        var line = await proc.StandardOutput.ReadLineAsync();
                        if (line == null) break;
                        if (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("47990", StringComparison.OrdinalIgnoreCase))
                        {
                            Log($"[Sunshine] {line}");
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (_lock)
                    {
                        if (ReferenceEquals(_proc, proc)) _proc = null;
                    }
                    StateChanged?.Invoke(false, "Sunshine parado");
                }
            });

            return true;
        }
        catch (Exception ex)
        {
            Log($"[Sunshine] Erro ao executar: {ex.Message}");
            StateChanged?.Invoke(false, $"Erro Sunshine: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        Process? p;
        lock (_lock)
        {
            p = _proc;
            _proc = null;
        }
        if (p != null)
        {
            try
            {
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch { }
            p.Dispose();
            Log("[Sunshine] Encerrado.");
            StateChanged?.Invoke(false, "Sunshine parado");
        }
    }

    public static void OpenWebUi()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://localhost:47990") { UseShellExecute = true });
        }
        catch { }
    }

    private async Task<string?> DownloadPortableAsync(CancellationToken token)
    {
        try
        {
            using var resp = await Http.GetAsync("https://api.github.com/repos/LizardByte/Sunshine/releases/latest", token);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(token);
            using var doc = JsonDocument.Parse(json);

            string? zipUrl = null;
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? "";
                    if (name.Contains("windows-portable", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(zipUrl))
            {
                Log("[Sunshine] Asset windows-portable.zip não encontrado no último release do GitHub.");
                return null;
            }

            Directory.CreateDirectory(LocalSunshineDir);
            var zipPath = Path.Combine(LocalSunshineDir, "sunshine-portable.zip");
            Log($"[Sunshine] Baixando {zipUrl}...");
            using (var dl = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                dl.EnsureSuccessStatusCode();
                await using var fs = File.Create(zipPath);
                await dl.Content.CopyToAsync(fs, token);
            }

            Log("[Sunshine] Extraindo pacote portátil...");
            ZipFile.ExtractToDirectory(zipPath, LocalSunshineDir, overwriteFiles: true);
            try { File.Delete(zipPath); } catch { }

            return FindSunshineExe();
        }
        catch (Exception ex)
        {
            Log($"[Sunshine] Falha no download: {ex.Message}");
            return null;
        }
    }

    private static void WriteLowLatencyConfig(string confPath, MonitorTarget? monitor)
    {
        var lines = new List<string>
        {
            "sunshine_name = LumaDesk-PC",
            "min_threads = 2",
            "fec_percentage = 20",
            "hevc_mode = 0",
            "capture = ddx"
        };
        if (monitor != null && !string.IsNullOrWhiteSpace(monitor.DeviceName))
        {
            lines.Add($"output_name = {monitor.DeviceName}");
        }
        File.WriteAllLines(confPath, lines);
    }

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LumaDesk/1.0");
        return c;
    }

    private void Log(string msg) => LogLine?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    public void Dispose() => Stop();
}
