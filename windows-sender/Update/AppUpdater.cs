using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace LumaDesk.Update;

public sealed record ReleaseUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotes,
    string DownloadUrl,
    string AssetName,
    string ReleasePageUrl
);

/// <summary>
/// Verificador e instalador de atualizações 100% Zero-ADM via GitHub Releases:
/// - Consulta https://api.github.com/repos/thunflan/WinKSink/releases/latest
/// - Compara versão semântica com a versão atual do executável
/// - Baixa LumaDesk.exe (ou .zip portátil) e substitui o executável atual via script em %TEMP% sem UAC.
/// </summary>
public static class AppUpdater
{
    public const string RepoOwner = "thunflan";
    public const string RepoName = "WinKSink";
    private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"LumaDesk-Windows/{GetCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return "1.0.0";
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static bool IsNewerVersion(string current, string candidate)
    {
        var c = ParseVersion(current);
        var n = ParseVersion(candidate);
        if (c == null || n == null) return false;
        return n > c;
    }

    private static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        int major = int.TryParse(parts[0], out var mj) ? mj : -1;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out var mn) ? mn : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out var pt) ? pt : 0;
        if (major < 0) return null;
        return new Version(major, minor, patch);
    }

    private static bool IsTrustedDownloadUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "github.com" || host.EndsWith(".githubusercontent.com");
    }

    public static async Task<ReleaseUpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : $"https://github.com/{RepoOwner}/{RepoName}/releases";
            var notes = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";
            var current = GetCurrentVersion();

            if (string.IsNullOrWhiteSpace(tag) || !IsNewerVersion(current, tag))
                return null;

            string? bestUrl = null;
            string? bestName = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() ?? "" : "";
                    if (!IsTrustedDownloadUrl(dl)) continue;

                    // Prefere o LumaDesk.exe direto; senão aceita o .zip portátil win64
                    if (name.Equals("LumaDesk.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        bestUrl = dl;
                        bestName = name;
                        break;
                    }
                    if (bestUrl == null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("win", StringComparison.OrdinalIgnoreCase))
                    {
                        bestUrl = dl;
                        bestName = name;
                    }
                }
            }

            if (string.IsNullOrEmpty(bestUrl) || string.IsNullOrEmpty(bestName))
                return null;

            return new ReleaseUpdateInfo(
                CurrentVersion: current,
                LatestVersion: tag.TrimStart('v', 'V'),
                ReleaseNotes: notes,
                DownloadUrl: bestUrl,
                AssetName: bestName,
                ReleasePageUrl: htmlUrl ?? $"https://github.com/{RepoOwner}/{RepoName}/releases"
            );
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Baixa a nova versão e agenda a substituição automática do LumaDesk.exe em modo Zero-ADM.
    /// Retorna true se o script de substituição foi iniciado (o app atual deve se encerrar logo após).
    /// </summary>
    public static async Task<bool> DownloadAndApplyUpdateAsync(
        ReleaseUpdateInfo update,
        Action<int>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!IsTrustedDownloadUrl(update.DownloadUrl)) return false;

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe)) return false;

        var stagingDir = Path.Combine(Path.GetTempPath(), "LumaDesk-Update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(stagingDir);

        var downloadedFile = Path.Combine(stagingDir, update.AssetName);
        using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"LumaDesk-Windows/{update.CurrentVersion}");
            using var resp = await dlClient.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(downloadedFile);
            var buf = new byte[64 * 1024];
            long readTotal = 0;
            int lastPct = -1;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (totalBytes > 0)
                {
                    int pct = (int)Math.Clamp(readTotal * 100 / totalBytes, 0, 100);
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        onProgress?.Invoke(pct);
                    }
                }
            }
        }

        string newExePath;
        if (downloadedFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var extractDir = Path.Combine(stagingDir, "extracted");
            ZipFile.ExtractToDirectory(downloadedFile, extractDir, overwriteFiles: true);
            var foundExe = Directory.GetFiles(extractDir, "LumaDesk.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrEmpty(foundExe)) return false;
            newExePath = foundExe;
        }
        else if (downloadedFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            newExePath = downloadedFile;
        }
        else
        {
            return false;
        }

        // Script .cmd em %TEMP% que espera o LumaDesk.exe atual sair, substitui e reinicia (100% Zero-ADM)
        var pid = Environment.ProcessId;
        var scriptPath = Path.Combine(Path.GetTempPath(), $"lumadesk-update-{pid}.cmd");
        var script = $"""
            @echo off
            setlocal
            :waitloop
            tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
            if not errorlevel 1 (
                timeout /t 1 /nobreak >NUL
                goto waitloop
            )
            move /Y "{newExePath}" "{currentExe}" >NUL 2>&1
            if errorlevel 1 (
                copy /Y "{newExePath}" "{currentExe}" >NUL 2>&1
            )
            start "" "{currentExe}"
            rmdir /S /Q "{stagingDir}" >NUL 2>&1
            del "%~f0" >NUL 2>&1
            """;

        await File.WriteAllTextAsync(scriptPath, script, System.Text.Encoding.Default, ct);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/C \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });

        return true;
    }
}
