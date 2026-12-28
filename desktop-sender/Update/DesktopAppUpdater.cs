using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LumaDesk.Desktop.Update;

public sealed record DesktopUpdateInfo(string CurrentVersion, string LatestVersion, string DownloadUrl, string AssetName);

/// <summary>
/// Auto-updater Zero-root para Linux (linux-x64) e macOS (osx-arm64 / osx-x64) via GitHub Releases.
/// </summary>
public static class DesktopAppUpdater
{
    private const string LatestApiUrl = "https://api.github.com/repos/thunflan/WinKSink/releases/latest";
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"LumaDesk-Desktop/{GetCurrentVersion()}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static string GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    private static string ExpectedAssetKeyword()
    {
        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "macos-arm64" : "macos-x64";
        return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
    }

    private static bool IsNewer(string current, string candidate)
    {
        static Version? Parse(string s)
        {
            var c = s.Trim().TrimStart('v', 'V').Split('-')[0];
            var p = c.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || !int.TryParse(p[0], out var mj)) return null;
            int mn = p.Length > 1 && int.TryParse(p[1], out var m) ? m : 0;
            int pt = p.Length > 2 && int.TryParse(p[2], out var t) ? t : 0;
            return new Version(mj, mn, pt);
        }
        var a = Parse(current);
        var b = Parse(candidate);
        return a != null && b != null && b > a;
    }

    private static bool IsTrustedUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (!string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var h = u.Host.ToLowerInvariant();
        return h == "github.com" || h.EndsWith(".githubusercontent.com");
    }

    public static async Task<DesktopUpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestApiUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var current = GetCurrentVersion();
            if (string.IsNullOrWhiteSpace(tag) || !IsNewer(current, tag)) return null;

            var keyword = ExpectedAssetKeyword();
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() ?? "" : "";
                    if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase) && IsTrustedUrl(dl))
                    {
                        return new DesktopUpdateInfo(current, tag.TrimStart('v', 'V'), dl, name);
                    }
                }
            }
            return null;
        }
        catch { return null; }
    }

    public static async Task<bool> DownloadAndApplyAsync(DesktopUpdateInfo info, Action<int>? onProgress = null, CancellationToken ct = default)
    {
        if (!IsTrustedUrl(info.DownloadUrl)) return false;
        var currentBin = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentBin) || !File.Exists(currentBin)) return false;

        var staging = Path.Combine(Path.GetTempPath(), "lumadesk-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(staging);
        var dlPath = Path.Combine(staging, info.AssetName);

        using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"LumaDesk-Desktop/{info.CurrentVersion}");
            using var resp = await dlClient.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? -1L;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(dlPath);
            var buf = new byte[64 * 1024];
            long read = 0;
            int lastPct = -1;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                read += n;
                if (total > 0)
                {
                    int pct = (int)Math.Clamp(read * 100 / total, 0, 100);
                    if (pct != lastPct) { lastPct = pct; onProgress?.Invoke(pct); }
                }
            }
        }

        string newBin = dlPath;
        if (dlPath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            var extDir = Path.Combine(staging, "ext");
            Directory.CreateDirectory(extDir);
            using var tar = Process.Start(new ProcessStartInfo("tar", $"-xzf \"{dlPath}\" -C \"{extDir}\"") { UseShellExecute = false });
            tar?.WaitForExit(15000);
            var found = Directory.GetFiles(extDir, "LumaDesk", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrEmpty(found)) return false;
            newBin = found;
        }

        var pid = Environment.ProcessId;
        var scriptPath = Path.Combine(Path.GetTempPath(), $"lumadesk-apply-{pid}.sh");
        var script = $"#!/bin/sh\nwhile kill -0 {pid} 2>/dev/null; do sleep 0.3; done\nchmod +x \"{newBin}\"\nmv -f \"{newBin}\" \"{currentBin}\"\n\"{currentBin}\" >/dev/null 2>&1 &\nrm -rf \"{staging}\" \"{scriptPath}\"\n";
        await File.WriteAllTextAsync(scriptPath, script, ct);
        Process.Start(new ProcessStartInfo("/bin/sh", $"\"{scriptPath}\"") { UseShellExecute = false, CreateNoWindow = true });
        return true;
    }
}
