using System.Runtime.InteropServices;

namespace LumaDesk.Desktop.Input;

/// <summary>
/// Injeção nativa de entrada 100% Zero-root para Linux (X11/XTest) e macOS (CoreGraphics).
/// </summary>
public sealed class CrossPlatformInput : IDisposable
{
    private readonly object _lock = new();
    private double _curX;
    private double _curY;
    private bool _leftHeld;
    private IntPtr _xDisplay;

    // ─── Linux X11 / XTest P/Invoke ─────────────────────────────────────
    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr displayName);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XWarpPointer(IntPtr display, IntPtr srcW, IntPtr dstW,
        int srcX, int srcY, uint srcWVal, uint srcHVal, int dstX, int dstY);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libXtst.so.6")]
    private static extern int XTestFakeButtonEvent(IntPtr display, uint button, bool isPress, ulong delay);

    // ─── macOS CoreGraphics P/Invoke ────────────────────────────────────
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { public double X; public double Y; }

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGEventCreateMouseEvent(IntPtr source, uint mouseType, CGPoint pos, uint mouseButton);

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGEventCreateScrollWheelEvent(IntPtr source, uint units, uint wheelCount, int wheel1);

    [DllImport(CoreGraphics)]
    private static extern void CGEventPost(uint tap, IntPtr evt);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr cf);

    private const uint kCGEventLeftMouseDown = 1;
    private const uint kCGEventLeftMouseUp = 2;
    private const uint kCGEventRightMouseDown = 3;
    private const uint kCGEventRightMouseUp = 4;
    private const uint kCGEventMouseMoved = 5;
    private const uint kCGEventLeftMouseDragged = 6;
    private const uint kCGEventOtherMouseDown = 25;
    private const uint kCGEventOtherMouseUp = 26;
    private const uint kCGHIDEventTap = 0;

    public CrossPlatformInput()
    {
        if (OperatingSystem.IsLinux())
        {
            try { _xDisplay = XOpenDisplay(IntPtr.Zero); } catch { _xDisplay = IntPtr.Zero; }
        }
    }

    public void MoveMouseAbsolute(int monX, int monY, int monW, int monH, float normX, float normY)
    {
        double x = monX + Math.Clamp(normX, 0f, 1f) * Math.Max(1, monW - 1);
        double y = monY + Math.Clamp(normY, 0f, 1f) * Math.Max(1, monH - 1);
        lock (_lock)
        {
            _curX = x;
            _curY = y;
            ApplyMoveLocked(x, y);
        }
    }

    public void MoveMouseRelative(float dx, float dy)
    {
        lock (_lock)
        {
            _curX = Math.Max(0, _curX + dx);
            _curY = Math.Max(0, _curY + dy);
            ApplyMoveLocked(_curX, _curY);
        }
    }

    public void MouseButton(int button, bool down)
    {
        lock (_lock)
        {
            if (button == 1) _leftHeld = down;
            if (OperatingSystem.IsLinux() && _xDisplay != IntPtr.Zero)
            {
                uint xBtn = button switch { 1 => 1u, 2 => 3u, 3 => 2u, _ => 1u };
                try
                {
                    XTestFakeButtonEvent(_xDisplay, xBtn, down, 0);
                    XFlush(_xDisplay);
                }
                catch { }
            }
            else if (OperatingSystem.IsMacOS())
            {
                uint evType = (button, down) switch
                {
                    (1, true) => kCGEventLeftMouseDown,
                    (1, false) => kCGEventLeftMouseUp,
                    (2, true) => kCGEventRightMouseDown,
                    (2, false) => kCGEventRightMouseUp,
                    (_, true) => kCGEventOtherMouseDown,
                    (_, false) => kCGEventOtherMouseUp
                };
                uint cgBtn = button == 2 ? 1u : (button == 3 ? 2u : 0u);
                PostMacMouse(evType, _curX, _curY, cgBtn);
            }
        }
    }

    public void MouseWheel(float vDelta)
    {
        int steps = (int)Math.Round(vDelta * 3f);
        if (steps == 0) steps = vDelta > 0 ? 1 : -1;
        lock (_lock)
        {
            if (OperatingSystem.IsLinux() && _xDisplay != IntPtr.Zero)
            {
                uint btn = steps > 0 ? 4u : 5u;
                int count = Math.Clamp(Math.Abs(steps), 1, 5);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        XTestFakeButtonEvent(_xDisplay, btn, true, 0);
                        XTestFakeButtonEvent(_xDisplay, btn, false, 0);
                    }
                    XFlush(_xDisplay);
                }
                catch { }
            }
            else if (OperatingSystem.IsMacOS())
            {
                try
                {
                    var ev = CGEventCreateScrollWheelEvent(IntPtr.Zero, 1, 1, steps);
                    if (ev != IntPtr.Zero)
                    {
                        CGEventPost(kCGHIDEventTap, ev);
                        CFRelease(ev);
                    }
                }
                catch { }
            }
        }
    }

    public void HandleTouchAsMouse(char action, int slot, int monX, int monY, int monW, int monH, float nx, float ny)
    {
        if (slot != 0) return;
        MoveMouseAbsolute(monX, monY, monW, monH, nx, ny);
        if (action == 'D') MouseButton(1, true);
        else if (action is 'U' or 'C') MouseButton(1, false);
    }

    public void ReleaseAll()
    {
        if (_leftHeld) MouseButton(1, false);
    }

    private void ApplyMoveLocked(double x, double y)
    {
        if (OperatingSystem.IsLinux() && _xDisplay != IntPtr.Zero)
        {
            try
            {
                XWarpPointer(_xDisplay, IntPtr.Zero, XDefaultRootWindow(_xDisplay), 0, 0, 0, 0, (int)Math.Round(x), (int)Math.Round(y));
                XFlush(_xDisplay);
            }
            catch { }
        }
        else if (OperatingSystem.IsMacOS())
        {
            uint evType = _leftHeld ? kCGEventLeftMouseDragged : kCGEventMouseMoved;
            PostMacMouse(evType, x, y, 0);
        }
    }

    private static void PostMacMouse(uint evType, double x, double y, uint btn)
    {
        try
        {
            var ev = CGEventCreateMouseEvent(IntPtr.Zero, evType, new CGPoint { X = x, Y = y }, btn);
            if (ev != IntPtr.Zero)
            {
                CGEventPost(kCGHIDEventTap, ev);
                CFRelease(ev);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        ReleaseAll();
        if (_xDisplay != IntPtr.Zero)
        {
            try { XCloseDisplay(_xDisplay); } catch { }
            _xDisplay = IntPtr.Zero;
        }
    }
}
