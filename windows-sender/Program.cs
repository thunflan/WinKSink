using System.Runtime.InteropServices;
using System.Windows;
using LumaDesk.Ui;

namespace LumaDesk;

internal static class Program
{
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [STAThread]
    private static void Main(string[] args)
    {
        // Garante coordenadas físicas 1:1 em monitores com escala 125%/150%/200% (corrige toque/mouse deslocado)
        try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch { }

        using var singleInstance = new Mutex(true, "Local\\LumaDesk_SingleInstance_Mutex", out bool isFirst);
        if (!isFirst)
        {
            return;
        }

        bool startMinimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        var window = new MainWindow(startMinimized);
        if (startMinimized)
        {
            app.MainWindow = window;
            app.Run();
        }
        else
        {
            app.Run(window);
        }
    }
}
