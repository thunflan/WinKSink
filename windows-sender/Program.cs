using System.Windows;
using LumaDesk.Ui;

namespace LumaDesk;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var singleInstance = new Mutex(true, "Local\\LumaDesk_SingleInstance_Mutex", out bool isFirst);
        if (!isFirst)
        {
            return;
        }

        var app = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        app.Run(new MainWindow());
    }
}
