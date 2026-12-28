using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LumaDesk.Desktop.Display;

public sealed record DesktopMonitor(
    int Index,
    string Name,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary,
    string AvFoundationIndex = "1"
)
{
    public override string ToString() =>
        $"{Name} ({Width}×{Height}{(IsPrimary ? " • Principal" : "")})";
}

/// <summary>
/// Enumera monitores no Linux (via xrandr) e no macOS (via system_profiler / ffmpeg avfoundation)
/// sem exigir privilégios de root.
/// </summary>
public static class DesktopMonitorEnumerator
{
    public static List<DesktopMonitor> GetMonitors()
    {
        if (OperatingSystem.IsMacOS()) return GetMacMonitors();
        if (OperatingSystem.IsLinux()) return GetLinuxMonitors();
        return [new DesktopMonitor(0, "Tela Principal", 0, 0, 1920, 1080, true)];
    }

    private static List<DesktopMonitor> GetLinuxMonitors()
    {
        var list = new List<DesktopMonitor>();
        try
        {
            var output = RunTool("xrandr", "--query", 2000);
            var rx = new Regex(@"^(\S+)\s+connected\s+(primary\s+)?(\d+)x(\d+)\+(\d+)\+(\d+)", RegexOptions.Multiline);
            int idx = 0;
            foreach (Match m in rx.Matches(output))
            {
                var name = m.Groups[1].Value;
                bool primary = !string.IsNullOrWhiteSpace(m.Groups[2].Value);
                int w = int.Parse(m.Groups[3].Value);
                int h = int.Parse(m.Groups[4].Value);
                int x = int.Parse(m.Groups[5].Value);
                int y = int.Parse(m.Groups[6].Value);
                list.Add(new DesktopMonitor(idx++, name, x, y, w, h, primary));
            }
        }
        catch { }

        if (list.Count == 0)
        {
            list.Add(new DesktopMonitor(0, "Display :0", 0, 0, 1920, 1080, true));
        }
        return list;
    }

    private static List<DesktopMonitor> GetMacMonitors()
    {
        var list = new List<DesktopMonitor>();
        try
        {
            // Descobre índices "Capture screen N" no ffmpeg avfoundation
            var ffOut = RunTool("ffmpeg", "-f avfoundation -list_devices true -i \"\"", 2500, readStderr: true);
            var rx = new Regex(@"\[(\d+)\]\s+Capture screen\s+(\d+)", RegexOptions.IgnoreCase);
            int idx = 0;
            foreach (Match m in rx.Matches(ffOut))
            {
                var avIdx = m.Groups[1].Value;
                var screenNum = m.Groups[2].Value;
                list.Add(new DesktopMonitor(
                    Index: idx,
                    Name: $"Tela macOS {int.Parse(screenNum) + 1}",
                    X: 0,
                    Y: 0,
                    Width: 1920,
                    Height: 1080,
                    IsPrimary: idx == 0,
                    AvFoundationIndex: avIdx));
                idx++;
            }
        }
        catch { }

        if (list.Count == 0)
        {
            list.Add(new DesktopMonitor(0, "Tela macOS 1", 0, 0, 1920, 1080, true, "1"));
        }
        return list;
    }

    private static string RunTool(string file, string args, int timeoutMs, bool readStderr = false)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc == null) return "";
            var text = readStderr ? proc.StandardError.ReadToEnd() : proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(timeoutMs);
            return text;
        }
        catch
        {
            return "";
        }
    }
}
