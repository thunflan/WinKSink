using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LumaDesk.Input;

/// <summary>
/// Controla o Teclado Virtual Touch nativo do Windows (TabTip / ITipInvocation) em modo 100% Zero-ADM.
/// - Toggle(): abre ou fecha imediatamente sob demanda.
/// - TryShowForTouchAsync(): chamado após um toque (PT_TOUCH) quando o modo automático está ativo;
///   abre o teclado touch do Windows se um campo editável/caret estiver focado e o teclado ainda não estiver visível.
/// </summary>
public static class WindowsTouchKeyboard
{
    private static readonly Guid ClsidUiHostNoLaunch = new("4CE576FA-83DC-4F88-951C-9D0782B4E376");
    private const uint GUI_CARETBLINKING = 0x00000001;
    private const uint WM_GETDLGCODE = 0x0087;
    private const uint DLGC_WANTCHARS = 0x0080;
    private const uint DLGC_HASSETSEL = 0x0008;

    private static long _lastAutoShowTicks;

    [ComImport]
    [Guid("37c994e7-432b-4834-a2f7-dce1f13b834b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        void Toggle(IntPtr hwnd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>
    /// Alterna (abre ou fecha) o Teclado Virtual Touch do Windows.
    /// </summary>
    public static void Toggle()
    {
        if (TryInvokeTipCom()) return;
        TryLaunchTabTip();
    }

    /// <summary>
    /// Abre o Teclado Virtual Touch do Windows caso ainda não esteja visível.
    /// </summary>
    public static void Show()
    {
        if (IsTouchKeyboardVisible()) return;
        Toggle();
    }

    /// <summary>
    /// Chamado após um toque na tela quando AutoTouchKeyboard está ativado.
    /// Aguarda brevemente o foco do Windows assentar e abre o teclado se houver caret/campo editável.
    /// </summary>
    public static void ScheduleShowIfTextFocused()
    {
        var now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastAutoShowTicks) < 450) return;
        Volatile.Write(ref _lastAutoShowTicks, now);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(95);
                if (IsTouchKeyboardVisible()) return;
                if (IsTextInputLikelyFocused())
                {
                    Toggle();
                }
            }
            catch { }
        });
    }

    private static bool IsTextInputLikelyFocused()
    {
        try
        {
            var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (!GetGUIThreadInfo(0, ref gti)) return false;

            if (gti.hwndCaret != IntPtr.Zero || (gti.flags & GUI_CARETBLINKING) != 0)
                return true;

            var focus = gti.hwndFocus != IntPtr.Zero ? gti.hwndFocus : gti.hwndActive;
            if (focus == IntPtr.Zero) return false;

            var sb = new StringBuilder(128);
            if (GetClassName(focus, sb, sb.Capacity) > 0)
            {
                var cls = sb.ToString();
                if (cls.Contains("Edit", StringComparison.OrdinalIgnoreCase) ||
                    cls.Contains("RichEdit", StringComparison.OrdinalIgnoreCase) ||
                    cls.Contains("Scintilla", StringComparison.OrdinalIgnoreCase) ||
                    cls.Contains("TextBox", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (SendMessageTimeout(focus, WM_GETDLGCODE, IntPtr.Zero, IntPtr.Zero, 0x0002, 40, out var res) != IntPtr.Zero)
            {
                uint code = (uint)res.ToInt64();
                if ((code & (DLGC_WANTCHARS | DLGC_HASSETSEL)) != 0)
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static bool IsTouchKeyboardVisible()
    {
        try
        {
            var hwnd = FindWindow("IPTip_Main_Window", null);
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out var rc))
            {
                if ((rc.Right - rc.Left) > 100 && (rc.Bottom - rc.Top) > 60)
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static bool TryInvokeTipCom()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidUiHostNoLaunch);
            if (type == null) return false;
            var obj = Activator.CreateInstance(type);
            if (obj is ITipInvocation tip)
            {
                try
                {
                    tip.Toggle(GetDesktopWindow());
                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
        }
        catch { }
        return false;
    }

    private static void TryLaunchTabTip()
    {
        try
        {
            var commonFiles = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
            var tabTip = Path.Combine(commonFiles, "microsoft shared", "ink", "TabTip.exe");
            if (!File.Exists(tabTip))
            {
                tabTip = @"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe";
            }
            if (File.Exists(tabTip))
            {
                Process.Start(new ProcessStartInfo(tabTip) { UseShellExecute = true });
            }
        }
        catch { }
    }
}
