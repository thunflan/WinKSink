using System.Runtime.InteropServices;

namespace LumaDesk.Display;

public sealed class MonitorTarget
{
    public int Index { get; init; }
    public IntPtr HMonitor { get; init; }
    public string DeviceName { get; init; } = "";
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int RefreshHz { get; init; }
    public bool IsPrimary { get; init; }
    public int DxgiAdapterIndex { get; init; } = -1;
    public int DxgiOutputIndex { get; init; } = -1;

    public string FriendlyLabel
    {
        get
        {
            var role = IsPrimary ? "Principal" : "Secundário / Dummy";
            var hz = RefreshHz > 0 ? $" • {RefreshHz}Hz" : "";
            return $"Monitor {Index + 1} ({role}) — {Width}×{Height}{hz}";
        }
    }

    public override string ToString() => FriendlyLabel;
}

/// <summary>
/// Enumera monitores com coordenadas FÍSICAS reais (imunes à escala DPI 125%/150%)
/// e resolve o índice exato de adaptador/saída DXGI para cada HMONITOR.
/// </summary>
public static class MonitorEnumerator
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const int CCHDEVICENAME = 32;
    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);

    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    public static List<MonitorTarget> GetMonitors()
    {
        var dxgiMap = MapMonitorsToDxgi();
        var list = new List<MonitorTarget>();
        int idx = 0;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (!GetMonitorInfoW(hMon, ref mi)) return true;

            int x = mi.rcMonitor.Left;
            int y = mi.rcMonitor.Top;
            int w = mi.rcMonitor.Right - mi.rcMonitor.Left;
            int h = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
            int hz = 60;

            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(mi.szDevice, ENUM_CURRENT_SETTINGS, ref dm))
            {
                if (dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                {
                    x = dm.dmPositionX;
                    y = dm.dmPositionY;
                    w = (int)dm.dmPelsWidth;
                    h = (int)dm.dmPelsHeight;
                }
                if (dm.dmDisplayFrequency > 0) hz = (int)dm.dmDisplayFrequency;
            }

            dxgiMap.TryGetValue(hMon, out var dxgi);
            list.Add(new MonitorTarget
            {
                Index = idx,
                HMonitor = hMon,
                DeviceName = mi.szDevice,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                RefreshHz = hz,
                IsPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0,
                DxgiAdapterIndex = dxgiMap.ContainsKey(hMon) ? dxgi.Adapter : -1,
                DxgiOutputIndex = dxgiMap.ContainsKey(hMon) ? dxgi.Output : idx
            });
            idx++;
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static unsafe Dictionary<IntPtr, (int Adapter, int Output)> MapMonitorsToDxgi()
    {
        var result = new Dictionary<IntPtr, (int, int)>();
        IntPtr factory = IntPtr.Zero;
        try
        {
            var iid = IID_IDXGIFactory1;
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero)
                return result;

            var factoryVtbl = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)factoryVtbl[12];

            for (uint a = 0; ; a++)
            {
                if (enumAdapters1(factory, a, out var adapter) == DXGI_ERROR_NOT_FOUND || adapter == IntPtr.Zero)
                    break;
                try
                {
                    var adapterVtbl = *(IntPtr**)adapter;
                    var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)adapterVtbl[7];

                    for (uint o = 0; ; o++)
                    {
                        if (enumOutputs(adapter, o, out var output) == DXGI_ERROR_NOT_FOUND || output == IntPtr.Zero)
                            break;
                        try
                        {
                            var outputVtbl = *(IntPtr**)output;
                            var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, out DXGI_OUTPUT_DESC, int>)outputVtbl[7];
                            if (getDesc(output, out var desc) >= 0 && desc.Monitor != IntPtr.Zero)
                            {
                                result[desc.Monitor] = ((int)a, (int)o);
                            }
                        }
                        finally
                        {
                            Marshal.Release(output);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        catch { }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
        return result;
    }
}
