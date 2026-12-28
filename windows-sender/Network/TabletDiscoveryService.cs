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
    TabletTransportKind Transport,
    string TabletId = "",
    bool ConnectRequestedByTablet = false)
{
    public string TransportLabel => Transport switch
    {
        TabletTransportKind.UsbTethering => "USB-C",
        TabletTransportKind.UsbAdb => "USB-C ADB",
        TabletTransportKind.WifiLan => "Wi-Fi",
        _ => "Manual"
    };

    public override string ToString() => $"{DeviceName} ({Ip} • {TransportLabel})";
}

/// <summary>
/// Descoberta automática bidirecional 100% Zero-ADM (sem abrir portas servidoras no Windows):
/// 1) Anuncia a identidade deste PC (clientId|pcName) nas sondas UDP :47997 e TCP WHOIS :47999,
///    permitindo que o app Android liste este PC na rede e inicie a conexão direto pelo tablet.
/// 2) Recebe de volta tabletId, resolução, suporte HEVC e eventual pedido de conexão do tablet.
/// 3) Se UDP estiver bloqueado no roteador, varre o /24 local via TCP WHOIS paralelo em ~1s.
/// </summary>
public sealed class TabletDiscoveryService : IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private long _lastAdbCheckTicks;
    private bool _adbForwarded;
    private volatile string _hintIp = "";
    private volatile string _clientId = "";
    private volatile string _pcName = "Windows PC";
    private int _cycleCount;
    private bool _hadDeviceLastCycle;

    public event Action<List<TabletEndpoint>>? DevicesUpdated;

    public void SetHintIp(string? ip)
    {
        _hintIp = (ip ?? "").Trim();
    }

    public void SetIdentity(string clientId, string pcName)
    {
        _clientId = LumaDesk.Security.LumaAuth.SanitizeField(clientId, 32);
        _pcName = LumaDesk.Security.LumaAuth.SanitizeField(pcName, 40);
    }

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
                _hadDeviceLastCycle = found.Count > 0;
                DevicesUpdated?.Invoke(found);
            }
            catch { }

            try { await Task.Delay(2000, token); } catch { break; }
        }
    }

    public async Task<List<TabletEndpoint>> ProbeOnceAsync(CancellationToken token)
    {
        _cycleCount++;
        bool doUnicastSweep = !_hadDeviceLastCycle || (_cycleCount % 2 == 1);

        var probeText = string.IsNullOrEmpty(_clientId)
            ? LumaFrameProtocol.DiscoverRequest
            : $"{LumaFrameProtocol.DiscoverRequest}|{_clientId}|{_pcName}";
        var probeBytes = Encoding.UTF8.GetBytes(probeText);
        var clients = new List<(UdpClient Client, TabletTransportKind Kind)>();
        var targetKinds = new Dictionary<IPAddress, TabletTransportKind>();
        var results = new List<TabletEndpoint>();
        var seenIps = new HashSet<string>();

        IPAddress? hintAddress = null;
        if (HostPortParser.TryParse(_hintIp, LumaFrameProtocol.DefaultMediaPort, out var hintHost, out _) &&
            IPAddress.TryParse(hintHost, out var parsedHint) &&
            parsedHint.AddressFamily == AddressFamily.InterNetwork &&
            !IPAddress.IsLoopback(parsedHint))
        {
            hintAddress = parsedHint;
        }

        try
        {
            foreach (var nif in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nif.OperationalStatus != OperationalStatus.Up) continue;
                if (nif.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var ipProps = nif.GetIPProperties();
                bool isUsb = IsUsbTetherInterface(nif);
                var kind = isUsb ? TabletTransportKind.UsbTethering : TabletTransportKind.WifiLan;

                foreach (var uni in ipProps.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(uni.Address))
                        continue;

                    UdpClient udp;
                    try
                    {
                        udp = new UdpClient(new IPEndPoint(uni.Address, 0)) { EnableBroadcast = true };
                    }
                    catch
                    {
                        continue;
                    }
                    clients.Add((udp, kind));

                    var targets = new List<IPAddress>();
                    if (isUsb)
                    {
                        foreach (var gw in ipProps.GatewayAddresses)
                        {
                            if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(gw.Address))
                            {
                                targets.Add(gw.Address);
                                targetKinds[gw.Address] = TabletTransportKind.UsbTethering;
                            }
                        }
                        if (!OperatingSystem.IsMacOS())
                        {
                            foreach (var dhcp in ipProps.DhcpServerAddresses)
                            {
                                if (dhcp.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(dhcp))
                                {
                                    targets.Add(dhcp);
                                    targetKinds[dhcp] = TabletTransportKind.UsbTethering;
                                }
                            }
                        }
                    }

                    var bcast = ComputeBroadcast(uni.Address, uni.IPv4Mask);
                    if (bcast != null)
                    {
                        targets.Add(bcast);
                        targetKinds.TryAdd(bcast, kind);
                    }
                    targets.Add(IPAddress.Broadcast);
                    if (hintAddress != null) targets.Add(hintAddress);

                    foreach (var target in targets.Distinct())
                    {
                        try
                        {
                            await udp.SendAsync(probeBytes, probeBytes.Length, new IPEndPoint(target, LumaFrameProtocol.DefaultDiscoveryPort));
                        }
                        catch { }
                    }

                    // Varredura rápida unicast no /24 privado para atravessar roteadores Wi-Fi que filtram broadcast
                    if (doUnicastSweep && IsPrivateIpv4(uni.Address))
                    {
                        var ipBytes = uni.Address.GetAddressBytes();
                        byte selfLast = ipBytes[3];
                        _ = Task.Run(() =>
                        {
                            var dst = new byte[4] { ipBytes[0], ipBytes[1], ipBytes[2], 0 };
                            for (int host = 1; host <= 254; host++)
                            {
                                if (token.IsCancellationRequested) break;
                                if (host == selfLast) continue;
                                dst[3] = (byte)host;
                                try
                                {
                                    udp.Send(probeBytes, probeBytes.Length, new IPEndPoint(new IPAddress(dst), LumaFrameProtocol.DefaultDiscoveryPort));
                                }
                                catch { }
                            }
                        }, token);
                    }
                }
            }
        }
        catch { }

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
                var loopbackClient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                clients.Add((loopbackClient, TabletTransportKind.UsbAdb));
                await loopbackClient.SendAsync(probeBytes, probeBytes.Length, new IPEndPoint(IPAddress.Loopback, LumaFrameProtocol.DefaultDiscoveryPort));
            }
            catch { }
        }

        // Coleta respostas de todos os UdpClients por interface em paralelo por até 650 ms
        using var listenCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        listenCts.CancelAfter(650);
        var listenToken = listenCts.Token;
        var resLock = new object();

        var listeners = clients.Select(entry => Task.Run(async () =>
        {
            while (!listenToken.IsCancellationRequested)
            {
                try
                {
                    var recv = await entry.Client.ReceiveAsync(listenToken);
                    var text = Encoding.UTF8.GetString(recv.Buffer).Trim();
                    if (!text.StartsWith(LumaFrameProtocol.DiscoverResponsePrefix + "|", StringComparison.Ordinal))
                        continue;

                    var parts = text.Split('|');
                    if (parts.Length < 6) continue;
                    var ip = recv.RemoteEndPoint.Address.ToString();

                    var kind = recv.RemoteEndPoint.Address.Equals(IPAddress.Loopback)
                        ? TabletTransportKind.UsbAdb
                        : ClassifyByReplyIp(ip, entry.Kind, targetKinds);

                    int mediaPort = int.TryParse(parts[2], out var mp) ? mp : LumaFrameProtocol.DefaultMediaPort;
                    int ctrlPort = int.TryParse(parts[3], out var cp) ? cp : LumaFrameProtocol.DefaultControlPort;
                    bool hevcOk = parts[5] == "1";
                    string tabletId = parts.Length >= 7 ? parts[6].Trim() : "";
                    string reqPcId = parts.Length >= 8 ? parts[7].Trim() : "";
                    bool reqMe = !string.IsNullOrEmpty(_clientId) &&
                        string.Equals(reqPcId, _clientId, StringComparison.OrdinalIgnoreCase);

                    lock (resLock)
                    {
                        if (!seenIps.Add(ip)) continue;
                        results.Add(new TabletEndpoint(
                            DeviceName: parts[1],
                            Ip: ip,
                            MediaPort: mediaPort,
                            ControlPort: ctrlPort,
                            ScreenSize: parts[4],
                            HevcSupported: hevcOk,
                            Transport: kind,
                            TabletId: tabletId,
                            ConnectRequestedByTablet: reqMe));
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { break; }
            }
        }, listenToken)).ToArray();

        try { await Task.WhenAll(listeners); } catch { }

        foreach (var entry in clients)
        {
            try { entry.Client.Dispose(); } catch { }
        }

        // Fallback TCP WHOIS (100% Zero-ADM): descobre automaticamente o IP do Android mesmo quando o roteador/firewall bloqueia UDP!
        if (results.Count == 0 && !token.IsCancellationRequested)
        {
            var tcpFound = await ProbeTcpSubnetAsync(hintAddress, targetKinds, token);
            foreach (var ep in tcpFound)
            {
                if (seenIps.Add(ep.Ip))
                {
                    results.Add(ep);
                }
            }
        }

        // Fallback se ADB estiver encaminhado mas UDP não atravessar forward (ADB encaminha TCP!)
        if (_adbForwarded && results.All(r => r.Transport != TabletTransportKind.UsbAdb))
        {
            var adbEp = await TryTcpWhoisAsync("127.0.0.1", LumaFrameProtocol.DefaultControlPort, TabletTransportKind.UsbAdb, 300, token);
            if (adbEp != null)
            {
                results.Add(adbEp);
            }
            else if (await CanTcpConnectAsync("127.0.0.1", LumaFrameProtocol.DefaultMediaPort, 250))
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

    private async Task<List<TabletEndpoint>> ProbeTcpSubnetAsync(
        IPAddress? hintAddress,
        Dictionary<IPAddress, TabletTransportKind> targetKinds,
        CancellationToken token)
    {
        var found = new List<TabletEndpoint>();
        var candidates = new List<(string Ip, TabletTransportKind Kind)>();
        var added = new HashSet<string>();

        void AddCandidate(string ip, TabletTransportKind kind)
        {
            if (added.Add(ip)) candidates.Add((ip, kind));
        }

        // 1. Prioridade máxima: último IP conhecido + gateways/DHCP de Ancoragem USB
        if (hintAddress != null)
        {
            AddCandidate(hintAddress.ToString(), ClassifyByReplyIp(hintAddress.ToString(), TabletTransportKind.WifiLan, targetKinds));
        }
        foreach (var kv in targetKinds.Where(k => k.Value == TabletTransportKind.UsbTethering))
        {
            AddCandidate(kv.Key.ToString(), TabletTransportKind.UsbTethering);
        }

        // Testa candidatos prioritários primeiro (retorna em <100ms se o tablet estiver no mesmo IP)
        if (candidates.Count > 0)
        {
            var fastTasks = candidates.Select(c =>
                TryTcpWhoisAsync(c.Ip, LumaFrameProtocol.DefaultControlPort, c.Kind, 350, token)).ToArray();
            var fastResults = await Task.WhenAll(fastTasks);
            foreach (var ep in fastResults)
            {
                if (ep != null) found.Add(ep);
            }
            if (found.Count > 0) return found;
        }

        // 2. Varredura paralela rápida no /24 privado local (encontra o Android automaticamente mesmo se o IP mudou por DHCP!)
        var sweepTargets = new List<(string Ip, TabletTransportKind Kind)>();
        try
        {
            foreach (var nif in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nif.OperationalStatus != OperationalStatus.Up) continue;
                if (nif.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = $"{nif.Name} {nif.Description}".ToLowerInvariant();
                if (desc.Contains("vethernet") || desc.Contains("wsl") || desc.Contains("hyper-v") ||
                    desc.Contains("virtualbox") || desc.Contains("vmware") || desc.Contains("docker"))
                    continue;

                bool isUsb = IsUsbTetherInterface(nif);
                var kind = isUsb ? TabletTransportKind.UsbTethering : TabletTransportKind.WifiLan;
                foreach (var uni in nif.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || !IsPrivateIpv4(uni.Address))
                        continue;
                    var b = uni.Address.GetAddressBytes();
                    byte selfLast = b[3];
                    for (int host = 1; host <= 254; host++)
                    {
                        if (host == selfLast) continue;
                        var ip = $"{b[0]}.{b[1]}.{b[2]}.{host}";
                        if (added.Add(ip)) sweepTargets.Add((ip, kind));
                    }
                }
            }
        }
        catch { }

        if (sweepTargets.Count == 0) return found;

        using var sem = new SemaphoreSlim(64);
        using var sweepCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var foundLock = new object();

        var tasks = sweepTargets.Select(async target =>
        {
            if (sweepCts.IsCancellationRequested) return;
            try
            {
                await sem.WaitAsync(sweepCts.Token);
            }
            catch { return; }

            try
            {
                if (sweepCts.IsCancellationRequested) return;
                var ep = await TryTcpWhoisAsync(target.Ip, LumaFrameProtocol.DefaultControlPort, target.Kind, 320, sweepCts.Token);
                if (ep != null)
                {
                    lock (foundLock) found.Add(ep);
                    // Achou o tablet — encerra o restante da varredura imediatamente!
                    sweepCts.Cancel();
                }
            }
            finally
            {
                sem.Release();
            }
        }).ToArray();

        try { await Task.WhenAll(tasks); } catch { }
        return found;
    }

    private async Task<TabletEndpoint?> TryTcpWhoisAsync(
        string ip,
        int controlPort,
        TabletTransportKind kind,
        int timeoutMs,
        CancellationToken token)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(ip, controlPort, cts.Token);
            if (!tcp.Connected) return null;

            var stream = tcp.GetStream();
            var whoisLine = string.IsNullOrEmpty(_clientId)
                ? "WHOIS\n"
                : $"WHOIS|{_clientId}|{_pcName}\n";
            var req = Encoding.UTF8.GetBytes(whoisLine);
            await stream.WriteAsync(req, cts.Token);
            await stream.FlushAsync(cts.Token);

            var buf = new byte[320];
            int n = await stream.ReadAsync(buf, cts.Token);
            if (n <= 0) return null;

            var line = Encoding.UTF8.GetString(buf, 0, n).Trim();
            if (!line.StartsWith("LUMADESK_WHOIS_OK|", StringComparison.Ordinal))
                return null;

            var parts = line.Split('|');
            string name = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "Tablet Android";
            int mediaPort = parts.Length >= 3 && int.TryParse(parts[2], out var mp) ? mp : LumaFrameProtocol.DefaultMediaPort;
            string screen = parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3] : "—";
            bool hevcOk = parts.Length >= 5 && parts[4] == "1";
            string tabletId = parts.Length >= 6 ? parts[5].Trim() : "";
            string reqPcId = parts.Length >= 7 ? parts[6].Trim() : "";
            bool reqMe = !string.IsNullOrEmpty(_clientId) &&
                string.Equals(reqPcId, _clientId, StringComparison.OrdinalIgnoreCase);

            return new TabletEndpoint(
                DeviceName: name,
                Ip: ip,
                MediaPort: mediaPort,
                ControlPort: controlPort,
                ScreenSize: screen,
                HevcSupported: hevcOk,
                Transport: kind,
                TabletId: tabletId,
                ConnectRequestedByTablet: reqMe);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsPrivateIpv4(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return false;
        if (b[0] == 10) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        if (b[0] == 172 && b[1] is >= 16 and <= 31) return true;
        return false;
    }

    private static bool IsUsbTetherInterface(NetworkInterface nif)
    {
        var desc = $"{nif.Name} {nif.Description}".ToLowerInvariant();
        return desc.Contains("rndis") || desc.Contains("usbncm") || desc.Contains("usb ncm") ||
               desc.Contains("usb ethernet") || desc.Contains("android");
    }

    private static TabletTransportKind ClassifyByReplyIp(
        string ip,
        TabletTransportKind interfaceKind,
        Dictionary<IPAddress, TabletTransportKind> targets)
    {
        if (interfaceKind == TabletTransportKind.UsbTethering) return TabletTransportKind.UsbTethering;
        if (IPAddress.TryParse(ip, out var parsed) && targets.TryGetValue(parsed, out var exact))
            return exact;
        var dot = ip.LastIndexOf('.');
        var prefix = dot >= 0 ? ip[..(dot + 1)] : "";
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
