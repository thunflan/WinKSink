using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using LumaDesk.Protocol;

namespace LumaDesk.Network;

public enum TabletTransportKind
{
    UsbTethering = 1,
    UsbAdb = 2,
    WifiLan = 3,
    Manual = 4
}

public sealed record TabletEndpoint(
    string DeviceName,
    string Ip,
    int MediaPort,
    int ControlPort,
    string ScreenSize,
    bool HevcSupported,
    TabletTransportKind Transport)
{
    public string TransportLabel => Transport switch
    {
        TabletTransportKind.UsbTethering => "USB-C",
        TabletTransportKind.UsbAdb => "USB-C ADB",
        TabletTransportKind.WifiLan => "Wi-Fi",
        _ => "Manual"
    };
}

/// <summary>
/// Descoberta automática 100% Zero-ADM (sem abrir portas servidoras no Windows):
/// 1) Envia sondas UDP de uma porta efêmera direto para o gateway/DHCP do USB Tethering e broadcast da LAN.
/// 2) Verifica silenciosamente se há dispositivo ADB online e aplica adb forward.
/// 3) Ordena automaticamente: USB Tethering > USB ADB > Wi-Fi.
/// </summary>
public sealed class TabletDiscoveryService : IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private long _lastAdbCheckTicks;
    private bool _adbForwarded;

    public event Action<List<TabletEndpoint>>? DevicesUpdated;

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    public bool TrySetupAdbForward(int mediaPort, int controlPort, out string detail)
    {
        try
        {
            var adb = FindAdb();
            if (adb == null)
            {
                detail = "adb.exe não encontrado (use Ancoragem USB no tablet — não precisa de ADB!)";
                return false;
            }
            var devs = RunQuick(adb, "devices", 2000);
            var hasDevice = devs.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .Any(l => l.Contains("\tdevice"));
            if (!hasDevice)
            {
                detail = "Nenhum tablet ADB autorizado encontrado.";
                return false;
            }

            RunQuick(adb, $"forward tcp:{mediaPort} tcp:{mediaPort}", 2000);
            RunQuick(adb, $"forward tcp:{controlPort} tcp:{controlPort}", 2000);
            _adbForwarded = true;
            detail = $"ADB pronto (127.0.0.1:{mediaPort}/{controlPort})";
            return true;
        }
        catch (Exception ex)
        {
            detail = $"Falha ADB: {ex.Message}";
            return false;
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var found = await ProbeOnceAsync(token);
                DevicesUpdated?.Invoke(found);
            }
            catch { }

            try { await Task.Delay(2000, token); } catch { break; }
        }
    }

    public async Task<List<TabletEndpoint>> ProbeOnceAsync(CancellationToken token)
    {
        var results = new List<TabletEndpoint>();
        var probeBytes = Encoding.UTF8.GetBytes(LumaFrameProtocol.DiscoverRequest);
        var targets = new Dictionary<IPAddress, TabletTransportKind>();

        try
        {
            foreach (var nif in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nif.OperationalStatus != OperationalStatus.Up) continue;
                if (nif.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var ipProps = nif.GetIPProperties();
                bool isUsb = IsUsbTetherInterface(nif);
                var kind = isUsb ? TabletTransportKind.UsbTethering : TabletTransportKind.WifiLan;

                if (isUsb)
                {
                    foreach (var gw in ipProps.GatewayAddresses)
                    {
                        if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(gw.Address))
                            targets[gw.Address] = TabletTransportKind.UsbTethering;
                    }
                    foreach (var dhcp in ipProps.DhcpServerAddresses)
                    {
                        if (dhcp.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(dhcp))
                            targets[dhcp] = TabletTransportKind.UsbTethering;
                    }
                }

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bcast = ComputeBroadcast(uni.Address, uni.IPv4Mask);
                    if (bcast != null && !targets.ContainsKey(bcast))
                    {
                        targets[bcast] = kind;
                    }
                }
            }
        }
        catch { }

        targets.TryAdd(IPAddress.Broadcast, TabletTransportKind.WifiLan);

        using var udp = new UdpClient(0) { EnableBroadcast = true };
        foreach (var target in targets.Keys)
        {
            try
            {
                await udp.SendAsync(probeBytes, probeBytes.Length, new IPEndPoint(target, LumaFrameProtocol.DefaultDiscoveryPort));
            }
            catch { }
        }

        // Checa ADB silenciosamente a cada 4 segundos sem travar a sonda UDP
        var now = Environment.TickCount64;
        if (now - _lastAdbCheckTicks >= 4000)
        {
            _lastAdbCheckTicks = now;
            _adbForwarded = TrySilentAdbCheck();
        }
        if (_adbForwarded)
        {
            try
            {
                await udp.SendAsync(probeBytes, probeBytes.Length, new IPEndPoint(IPAddress.Loopback, LumaFrameProtocol.DefaultDiscoveryPort));
            }
            catch { }
        }

        var deadline = Environment.TickCount64 + 450;
        var seenIps = new HashSet<string>();
        while (Environment.TickCount64 < deadline && !token.IsCancellationRequested)
        {
            var remain = (int)Math.Max(10, deadline - Environment.TickCount64);
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            waitCts.CancelAfter(remain);
            try
            {
                var recv = await udp.ReceiveAsync(waitCts.Token);
                var text = Encoding.UTF8.GetString(recv.Buffer).Trim();
                if (!text.StartsWith(LumaFrameProtocol.DiscoverResponsePrefix + "|", StringComparison.Ordinal))
                    continue;

                var parts = text.Split('|');
                if (parts.Length < 6) continue;
                var ip = recv.RemoteEndPoint.Address.ToString();
                if (!seenIps.Add(ip)) continue;

                var kind = recv.RemoteEndPoint.Address.Equals(IPAddress.Loopback)
                    ? TabletTransportKind.UsbAdb
                    : ClassifyByReplyIp(ip, targets);

                int mediaPort = int.TryParse(parts[2], out var mp) ? mp : LumaFrameProtocol.DefaultMediaPort;
                int ctrlPort = int.TryParse(parts[3], out var cp) ? cp : LumaFrameProtocol.DefaultControlPort;
                bool hevcOk = parts[5] == "1";

                results.Add(new TabletEndpoint(
                    DeviceName: parts[1],
                    Ip: ip,
                    MediaPort: mediaPort,
                    ControlPort: ctrlPort,
                    ScreenSize: parts[4],
                    HevcSupported: hevcOk,
                    Transport: kind));
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }

        // Fallback se ADB estiver encaminhado mas UDP não atravessar forward (ADB encaminha TCP!)
        if (_adbForwarded && results.All(r => r.Transport != TabletTransportKind.UsbAdb))
        {
            if (await CanTcpConnectAsync("127.0.0.1", LumaFrameProtocol.DefaultMediaPort, 200))
            {
                results.Add(new TabletEndpoint(
                    DeviceName: "Tablet (USB ADB)",
                    Ip: "127.0.0.1",
                    MediaPort: LumaFrameProtocol.DefaultMediaPort,
                    ControlPort: LumaFrameProtocol.DefaultControlPort,
                    ScreenSize: "—",
                    HevcSupported: true,
                    Transport: TabletTransportKind.UsbAdb));
            }
        }

        return results.OrderBy(r => (int)r.Transport).ThenBy(r => r.DeviceName).ToList();
    }

    private static bool IsUsbTetherInterface(NetworkInterface nif)
    {
        var desc = $"{nif.Name} {nif.Description}".ToLowerInvariant();
        if (desc.Contains("rndis") || desc.Contains("usbncm") || desc.Contains("usb ncm") ||
            desc.Contains("usb ethernet") || desc.Contains("android"))
            return true;
        return false;
    }

    private static TabletTransportKind ClassifyByReplyIp(string ip, Dictionary<IPAddress, TabletTransportKind> targets)
    {
        if (IPAddress.TryParse(ip, out var parsed) && targets.TryGetValue(parsed, out var exact))
            return exact;
        var prefix = ip[..(ip.LastIndexOf('.') + 1)];
        if (prefix.StartsWith("192.168.42.") || prefix.StartsWith("192.168.43.") ||
            targets.Any(kv => kv.Value == TabletTransportKind.UsbTethering && kv.Key.ToString().StartsWith(prefix)))
            return TabletTransportKind.UsbTethering;
        return TabletTransportKind.WifiLan;
    }

    private static IPAddress? ComputeBroadcast(IPAddress ip, IPAddress? mask)
    {
        if (mask == null) return null;
        var ib = ip.GetAddressBytes();
        var mb = mask.GetAddressBytes();
        if (ib.Length != 4 || mb.Length != 4) return null;
        var outBytes = new byte[4];
        for (int i = 0; i < 4; i++) outBytes[i] = (byte)(ib[i] | ~mb[i]);
        return new IPAddress(outBytes);
    }

    private static bool TrySilentAdbCheck()
    {
        try
        {
            var adb = FindAdb();
            if (adb == null) return false;
            var devs = RunQuick(adb, "devices", 1500);
            var hasDevice = devs.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .Any(l => l.Contains("\tdevice"));
            if (!hasDevice) return false;

            RunQuick(adb, $"forward tcp:{LumaFrameProtocol.DefaultMediaPort} tcp:{LumaFrameProtocol.DefaultMediaPort}", 1500);
            RunQuick(adb, $"forward tcp:{LumaFrameProtocol.DefaultControlPort} tcp:{LumaFrameProtocol.DefaultControlPort}", 1500);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> CanTcpConnectAsync(string host, int port, int timeoutMs)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token);
            return tcp.Connected;
        }
        catch { return false; }
    }

    private static string? FindAdb()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "adb.exe");
        if (File.Exists(local)) return local;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), "adb.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string RunQuick(string fileName, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc == null) return "";
        var output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(timeoutMs);
        return output;
    }

    public void Dispose()
    {
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        _loopTask = null;
    }
}
