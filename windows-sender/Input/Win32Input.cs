using System.Runtime.InteropServices;

namespace LumaDesk.Input;

/// <summary>
/// Injeção nativa 100% Zero-ADM em modo usuário via user32.dll:
/// - Mouse absoluto/relativo, botões (Esq/Dir/Meio/Voltar/Avançar) e scroll V/H.
/// - Teclado com ScanCode + VirtualKey e caracteres Unicode (ABNT2: ç, ã, é...).
/// - Caneta Windows Ink (PT_PEN: pressão 0..1024, tiltX/Y, hover, barrel, eraser).
/// - Multi-touch nativo do Windows (PT_TOUCH: até 10 dedos simultâneos).
/// </summary>
public sealed class Win32Input : IDisposable
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x01000;
    private const uint XBUTTON1 = 0x0001;
    private const uint XBUTTON2 = 0x0002;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint MAPVK_VK_TO_VSC = 0;

    private const uint PT_TOUCH = 0x00000002;
    private const uint PT_PEN = 0x00000003;
    private const uint POINTER_FEEDBACK_DEFAULT = 1;

    private const uint POINTER_FLAG_NONE = 0x00000000;
    private const uint POINTER_FLAG_INRANGE = 0x00000002;
    private const uint POINTER_FLAG_INCONTACT = 0x00000004;
    private const uint POINTER_FLAG_DOWN = 0x00010000;
    private const uint POINTER_FLAG_UPDATE = 0x00020000;
    private const uint POINTER_FLAG_UP = 0x00040000;
    private const uint POINTER_FLAG_CANCELED = 0x00080000;

    private const uint PEN_FLAG_BARREL = 0x00000001;
    private const uint PEN_FLAG_INVERTED = 0x00000002;
    private const uint PEN_FLAG_ERASER = 0x00000004;

    private const uint PEN_MASK_PRESSURE = 0x00000001;
    private const uint PEN_MASK_TILT_X = 0x00000004;
    private const uint PEN_MASK_TILT_Y = 0x00000008;

    private const uint TOUCH_MASK_CONTACTAREA = 0x00000001;
    private const uint TOUCH_MASK_ORIENTATION = 0x00000002;
    private const uint TOUCH_MASK_PRESSURE = 0x00000004;

    private const int MAX_TOUCH_CONTACTS = 10;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint mode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(IntPtr device, POINTER_TYPE_INFO[] pointerInfo, uint count);

    [DllImport("user32.dll")]
    private static extern void DestroySyntheticPointerDevice(IntPtr device);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public uint pointerType;
        public uint pointerId;
        public uint frameId;
        public uint pointerFlags;
        public IntPtr sourceDevice;
        public IntPtr hwndTarget;
        public POINT ptPixelLocation;
        public POINT ptHimetricLocation;
        public POINT ptPixelLocationRaw;
        public POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags;
        public uint touchMask;
        public RECT rcContact;
        public RECT rcContactRaw;
        public uint orientation;
        public uint pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint penFlags;
        public uint penMask;
        public uint pressure;
        public uint rotation;
        public int tiltX;
        public int tiltY;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct POINTER_TYPE_UNION
    {
        [FieldOffset(0)] public POINTER_TOUCH_INFO touchInfo;
        [FieldOffset(0)] public POINTER_PEN_INFO penInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TYPE_INFO
    {
        public uint type;
        public POINTER_TYPE_UNION info;
    }

    private readonly object _lock = new();
    private IntPtr _penDevice;
    private IntPtr _touchDevice;
    private bool _syntheticAttempted;

    private readonly HashSet<int> _heldKeys = [];
    private readonly HashSet<int> _heldButtons = [];
    private readonly TouchSlot[] _touchSlots = new TouchSlot[MAX_TOUCH_CONTACTS];
    private bool _penInContact;
    private POINT _lastPenPoint;

    private struct TouchSlot
    {
        public bool Active;
        public int X;
        public int Y;
    }

    private void EnsureSyntheticDevices()
    {
        if (_syntheticAttempted) return;
        _syntheticAttempted = true;
        try
        {
            _penDevice = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_DEFAULT);
        }
        catch { _penDevice = IntPtr.Zero; }
        try
        {
            _touchDevice = CreateSyntheticPointerDevice(PT_TOUCH, MAX_TOUCH_CONTACTS, POINTER_FEEDBACK_DEFAULT);
        }
        catch { _touchDevice = IntPtr.Zero; }
    }

    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public void MoveMouseAbsolute(int monX, int monY, int monW, int monH, float normX, float normY)
    {
        int x = monX + (int)Math.Clamp(Math.Round(normX * Math.Max(1, monW - 1)), 0, Math.Max(0, monW - 1));
        int y = monY + (int)Math.Clamp(Math.Round(normY * Math.Max(1, monH - 1)), 0, Math.Max(0, monH - 1));

        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (vw > 1 && vh > 1)
        {
            int absX = (int)Math.Clamp(Math.Round((x - vx) * 65535.0 / (vw - 1)), 0, 65535);
            int absY = (int)Math.Clamp(Math.Round((y - vy) * 65535.0 / (vh - 1)), 0, 65535);
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = absX,
                        dy = absY,
                        dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
                    }
                }
            };
            if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) > 0) return;
        }
        SetCursorPos(x, y);
    }

    public void MoveMouseRelative(float dxPx, float dyPx)
    {
        int dx = (int)Math.Round(dxPx);
        int dy = (int)Math.Round(dyPx);
        if (dx == 0 && dy == 0) return;

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public void MouseButton(int button, bool down)
    {
        uint flag;
        uint mouseData = 0;
        switch (button)
        {
            case 0: flag = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
            case 1: flag = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
            case 2: flag = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
            case 3: flag = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; mouseData = XBUTTON1; break;
            case 4: flag = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; mouseData = XBUTTON2; break;
            default: return;
        }

        lock (_lock)
        {
            if (down) _heldButtons.Add(button);
            else _heldButtons.Remove(button);
        }

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT { dwFlags = flag, mouseData = mouseData }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public void MouseWheel(float vNotches, float hNotches)
    {
        int vData = (int)Math.Round(vNotches * 120f);
        int hData = (int)Math.Round(hNotches * 120f);
        if (vData != 0)
        {
            SendInput(1, [new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT { mouseData = unchecked((uint)vData), dwFlags = MOUSEEVENTF_WHEEL }
                }
            }], Marshal.SizeOf<INPUT>());
        }
        if (hData != 0)
        {
            SendInput(1, [new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT { mouseData = unchecked((uint)hData), dwFlags = MOUSEEVENTF_HWHEEL }
                }
            }], Marshal.SizeOf<INPUT>());
        }
    }

    public void KeyEvent(int vkCode, bool down)
    {
        if (vkCode is <= 0 or > 0xFF) return;
        lock (_lock)
        {
            if (down) _heldKeys.Add(vkCode);
            else _heldKeys.Remove(vkCode);
        }

        uint flags = down ? 0u : KEYEVENTF_KEYUP;
        if (IsExtendedKey(vkCode)) flags |= KEYEVENTF_EXTENDEDKEY;
        ushort scan = (ushort)MapVirtualKeyW((uint)vkCode, MAPVK_VK_TO_VSC);

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = (ushort)vkCode, wScan = scan, dwFlags = flags }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public void UnicodeText(int codePoint)
    {
        if (codePoint <= 0 || codePoint > 0x10FFFF) return;
        var text = char.ConvertFromUtf32(codePoint);
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (char ch in text)
        {
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE }
                }
            });
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP }
                }
            });
        }
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public void InjectTouch(char action, int slotId, int monX, int monY, int monW, int monH, float normX, float normY)
    {
        if (slotId is < 0 or >= MAX_TOUCH_CONTACTS) return;

        int px = monX + (int)Math.Clamp(normX * monW, 0, Math.Max(0, monW - 1));
        int py = monY + (int)Math.Clamp(normY * monH, 0, Math.Max(0, monH - 1));

        lock (_lock)
        {
            EnsureSyntheticDevices();
            if (_touchDevice == IntPtr.Zero)
            {
                // Fallback seguro para mouse se a versão do Windows não suportar SyntheticPointer
                if (slotId == 0)
                {
                    MoveMouseAbsolute(monX, monY, monW, monH, normX, normY);
                    if (action == 'D') MouseButton(0, true);
                    else if (action is 'U' or 'C') MouseButton(0, false);
                }
                return;
            }

            if (action == 'D')
            {
                _touchSlots[slotId] = new TouchSlot { Active = true, X = px, Y = py };
            }
            else if (action == 'M')
            {
                if (!_touchSlots[slotId].Active) return;
                _touchSlots[slotId] = new TouchSlot { Active = true, X = px, Y = py };
            }
            else if (action is 'U' or 'C')
            {
                if (!_touchSlots[slotId].Active) return;
                _touchSlots[slotId].X = px;
                _touchSlots[slotId].Y = py;
            }
            else return;

            var batch = new List<POINTER_TYPE_INFO>(MAX_TOUCH_CONTACTS);
            for (int i = 0; i < MAX_TOUCH_CONTACTS; i++)
            {
                if (!_touchSlots[i].Active) continue;
                uint flags;
                if (i == slotId && action == 'D')
                    flags = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN;
                else if (i == slotId && action == 'U')
                    flags = POINTER_FLAG_UP;
                else if (i == slotId && action == 'C')
                    flags = POINTER_FLAG_UP | POINTER_FLAG_CANCELED;
                else
                    flags = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_UPDATE;

                var pt = new POINT { X = _touchSlots[i].X, Y = _touchSlots[i].Y };
                batch.Add(new POINTER_TYPE_INFO
                {
                    type = PT_TOUCH,
                    info = new POINTER_TYPE_UNION
                    {
                        touchInfo = new POINTER_TOUCH_INFO
                        {
                            pointerInfo = new POINTER_INFO
                            {
                                pointerType = PT_TOUCH,
                                pointerId = (uint)i,
                                pointerFlags = flags,
                                ptPixelLocation = pt,
                                ptPixelLocationRaw = pt
                            },
                            touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_ORIENTATION | TOUCH_MASK_PRESSURE,
                            rcContact = new RECT { Left = pt.X - 2, Top = pt.Y - 2, Right = pt.X + 2, Bottom = pt.Y + 2 },
                            rcContactRaw = new RECT { Left = pt.X - 2, Top = pt.Y - 2, Right = pt.X + 2, Bottom = pt.Y + 2 },
                            orientation = 90,
                            pressure = 512
                        }
                    }
                });
            }

            if (action is 'U' or 'C') _touchSlots[slotId].Active = false;

            if (batch.Count > 0)
            {
                InjectSyntheticPointerInput(_touchDevice, batch.ToArray(), (uint)batch.Count);
            }
        }
    }

    public void InjectPen(char action, int monX, int monY, int monW, int monH, float normX, float normY, float pressure, int tiltX, int tiltY, int penFlagsRaw)
    {
        int px = monX + (int)Math.Clamp(normX * monW, 0, Math.Max(0, monW - 1));
        int py = monY + (int)Math.Clamp(normY * monH, 0, Math.Max(0, monH - 1));

        lock (_lock)
        {
            EnsureSyntheticDevices();
            if (_penDevice == IntPtr.Zero)
            {
                MoveMouseAbsolute(monX, monY, monW, monH, normX, normY);
                if (action == 'D') MouseButton(0, true);
                else if (action is 'U' or 'X') MouseButton(0, false);
                return;
            }

            uint pFlags = action switch
            {
                'H' => POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE,
                'D' => POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN,
                'M' => _penInContact
                    ? POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_UPDATE
                    : POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE,
                'U' => POINTER_FLAG_INRANGE | POINTER_FLAG_UP,
                _ => POINTER_FLAG_UPDATE
            };

            _penInContact = action == 'D' || (action == 'M' && _penInContact);
            _lastPenPoint = new POINT { X = px, Y = py };

            uint penFlags = 0;
            if ((penFlagsRaw & 0x01) != 0) penFlags |= PEN_FLAG_BARREL;
            if ((penFlagsRaw & 0x02) != 0) penFlags |= PEN_FLAG_INVERTED | PEN_FLAG_ERASER;

            var item = new POINTER_TYPE_INFO
            {
                type = PT_PEN,
                info = new POINTER_TYPE_UNION
                {
                    penInfo = new POINTER_PEN_INFO
                    {
                        pointerInfo = new POINTER_INFO
                        {
                            pointerType = PT_PEN,
                            pointerId = 1,
                            pointerFlags = pFlags,
                            ptPixelLocation = _lastPenPoint,
                            ptPixelLocationRaw = _lastPenPoint
                        },
                        penFlags = penFlags,
                        penMask = PEN_MASK_PRESSURE | PEN_MASK_TILT_X | PEN_MASK_TILT_Y,
                        pressure = (uint)Math.Clamp((int)Math.Round(pressure * 1024f), 0, 1024),
                        tiltX = Math.Clamp(tiltX, -90, 90),
                        tiltY = Math.Clamp(tiltY, -90, 90)
                    }
                }
            };

            InjectSyntheticPointerInput(_penDevice, [item], 1);
        }
    }

    public void ReleaseAll()
    {
        int[] keys;
        int[] buttons;
        lock (_lock)
        {
            keys = _heldKeys.ToArray();
            buttons = _heldButtons.ToArray();
            _heldKeys.Clear();
            _heldButtons.Clear();

            if (_penDevice != IntPtr.Zero && _penInContact)
            {
                var lift = new POINTER_TYPE_INFO
                {
                    type = PT_PEN,
                    info = new POINTER_TYPE_UNION
                    {
                        penInfo = new POINTER_PEN_INFO
                        {
                            pointerInfo = new POINTER_INFO
                            {
                                pointerType = PT_PEN,
                                pointerId = 1,
                                pointerFlags = POINTER_FLAG_UP | POINTER_FLAG_CANCELED,
                                ptPixelLocation = _lastPenPoint,
                                ptPixelLocationRaw = _lastPenPoint
                            }
                        }
                    }
                };
                try { InjectSyntheticPointerInput(_penDevice, [lift], 1); } catch { }
                _penInContact = false;
            }

            if (_touchDevice != IntPtr.Zero)
            {
                var lifts = new List<POINTER_TYPE_INFO>();
                for (int i = 0; i < MAX_TOUCH_CONTACTS; i++)
                {
                    if (!_touchSlots[i].Active) continue;
                    var pt = new POINT { X = _touchSlots[i].X, Y = _touchSlots[i].Y };
                    lifts.Add(new POINTER_TYPE_INFO
                    {
                        type = PT_TOUCH,
                        info = new POINTER_TYPE_UNION
                        {
                            touchInfo = new POINTER_TOUCH_INFO
                            {
                                pointerInfo = new POINTER_INFO
                                {
                                    pointerType = PT_TOUCH,
                                    pointerId = (uint)i,
                                    pointerFlags = POINTER_FLAG_UP | POINTER_FLAG_CANCELED,
                                    ptPixelLocation = pt,
                                    ptPixelLocationRaw = pt
                                }
                            }
                        }
                    });
                    _touchSlots[i].Active = false;
                }
                if (lifts.Count > 0)
                {
                    try { InjectSyntheticPointerInput(_touchDevice, lifts.ToArray(), (uint)lifts.Count); } catch { }
                }
            }
        }

        foreach (var vk in keys) KeyEvent(vk, false);
        foreach (var btn in buttons) MouseButton(btn, false);
    }

    public void Dispose()
    {
        ReleaseAll();
        lock (_lock)
        {
            if (_penDevice != IntPtr.Zero)
            {
                try { DestroySyntheticPointerDevice(_penDevice); } catch { }
                _penDevice = IntPtr.Zero;
            }
            if (_touchDevice != IntPtr.Zero)
            {
                try { DestroySyntheticPointerDevice(_touchDevice); } catch { }
                _touchDevice = IntPtr.Zero;
            }
        }
    }

    private static bool IsExtendedKey(int vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0x6F or 0xA3 or 0xA5;
}
