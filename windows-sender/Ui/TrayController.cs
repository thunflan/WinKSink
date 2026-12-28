using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LumaDesk.Ui;

/// <summary>
/// Controlador da bandeja do sistema (System Tray) com ícone vetorial Dark Obsidian
/// gerado em memória via GDI+ (dispensa arquivo .ico externo).
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _audioItem;
    private readonly Forms.ToolStripMenuItem _disconnectItem;
    private readonly Drawing.Icon _icon;

    public TrayController(
        Action onOpen,
        Action onToggleAudio,
        Action onDisconnect,
        Action onExit)
    {
        _icon = BuildObsidianIcon();

        var menu = new Forms.ContextMenuStrip
        {
            BackColor = Drawing.Color.FromArgb(0x13, 0x17, 0x20),
            ForeColor = Drawing.Color.FromArgb(0xF3, 0xF6, 0xFA),
            ShowImageMargin = false
        };

        var openItem = new Forms.ToolStripMenuItem("Abrir LumaDesk", null, (_, _) => onOpen());
        _audioItem = new Forms.ToolStripMenuItem("Áudio: OFF", null, (_, _) => onToggleAudio());
        _disconnectItem = new Forms.ToolStripMenuItem("Desconectar", null, (_, _) => onDisconnect());
        var exitItem = new Forms.ToolStripMenuItem("Sair do LumaDesk", null, (_, _) => onExit());

        menu.Items.Add(openItem);
        menu.Items.Add(_audioItem);
        menu.Items.Add(_disconnectItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "LumaDesk — Pronto",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => onOpen();
    }

    public void UpdateState(string statusText, bool connected, bool audioEnabled)
    {
        var tip = $"LumaDesk — {statusText}";
        if (tip.Length > 63) tip = tip[..63];
        _notifyIcon.Text = tip;
        _audioItem.Text = audioEnabled ? "Áudio: ON" : "Áudio: OFF";
        _disconnectItem.Enabled = connected;
    }

    public void ShowBalloon(string title, string text)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2000, title, text, Forms.ToolTipIcon.None);
        }
        catch { }
    }

    private static Drawing.Icon BuildObsidianIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/lumadesk.ico"));
            if (res?.Stream != null)
            {
                using var s = res.Stream;
                return new Drawing.Icon(s, new Drawing.Size(32, 32));
            }
        }
        catch { }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var extracted = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
