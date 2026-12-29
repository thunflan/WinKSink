import Foundation
import Network
import UIKit

struct DiscoveredPC: Identifiable, Equatable {
    var id: String { pcId }
    let pcId: String
    let pcName: String
    let ip: String
    let isTrusted: Bool
    let lastSeen: Date
}

struct IosReleaseInfo {
    let currentVersion: String
    let latestVersion: String
    let releaseUrl: URL
}

/// Gerenciador de rede, segurança (PIN HMAC-SHA256), descoberta bidirecional (UDP + TCP WHOIS)
/// e recepção de mídia LumaFrame v1 para iPhone e iPad.
final class LumaReceiverSession: ObservableObject {
    @Published var isListening = false
    @Published var isConnected = false
    @Published var statusMessage = "Pronto para conectar"
    @Published var localIps: [String] = []
    @Published var pairingPin: String = ""
    @Published var trustedCount: Int = 0
    @Published var discoveredPcs: [DiscoveredPC] = []
    @Published var pendingConnectPcId: String = ""
    @Published var fillScreen: Bool = false {
        didSet { renderer.setFillScreen(fillScreen) }
    }
    @Published var availableUpdate: IosReleaseInfo?

    let renderer = HardwareVideoRenderer()

    private let queue = DispatchQueue(label: "com.lumadesk.ios.net", qos: .userInteractive)
    private let secLock = NSLock()
    private var tabletId: String = ""
    private var trustedSecrets: [String: String] = [:]
    private var seenPcs: [String: DiscoveredPC] = [:]
    private var pendingConnectExpires: Date = .distantPast
    private var activeSessionToken: String?
    private var activeSessionIp: String?
    private var failedAttempts = 0
    private var lockedUntil: Date = .distantPast

    private var controlListener: NWListener?
    private var mediaListener: NWListener?
    private var discoveryListener: NWListener?
    private var activeControlConn: NWConnection?
    private var activeMediaConn: NWConnection?
    private var timer: Timer?

    init() {
        loadSecurityState()
        refreshLocalIps()
        checkForGitHubUpdate()
    }

    func start() {
        guard !isListening else { return }
        isListening = true
        statusMessage = "Aguardando LumaDesk no PC..."
        startControlListener()
        startMediaListener()
        startDiscoveryListener()

        DispatchQueue.main.async {
            self.timer?.invalidate()
            self.timer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
                self?.refreshLocalIps()
                self?.pruneAndPublishPcs()
            }
        }
    }

    func stop() {
        isListening = false
        isConnected = false
        timer?.invalidate()
        timer = nil
        controlListener?.cancel()
        mediaListener?.cancel()
        discoveryListener?.cancel()
        activeControlConn?.cancel()
        activeMediaConn?.cancel()
        controlListener = nil
        mediaListener = nil
        discoveryListener = nil
        activeControlConn = nil
        activeMediaConn = nil
        DispatchQueue.main.async {
            UIApplication.shared.isIdleTimerDisabled = false
            self.statusMessage = "Pausado"
        }
    }

    func regeneratePin() {
        secLock.lock()
        failedAttempts = 0
        lockedUntil = .distantPast
        let pin = LumaAuth.generatePin6()
        secLock.unlock()
        DispatchQueue.main.async { self.pairingPin = pin }
    }

    func clearTrustedPcs() {
        secLock.lock()
        trustedSecrets.removeAll()
        UserDefaults.standard.removeObject(forKey: "lumadesk_trusted_pcs")
        for (k, v) in seenPcs {
            seenPcs[k] = DiscoveredPC(pcId: v.pcId, pcName: v.pcName, ip: v.ip, isTrusted: false, lastSeen: v.lastSeen)
        }
        secLock.unlock()
        pruneAndPublishPcs()
        DispatchQueue.main.async {
            self.trustedCount = 0
            self.statusMessage = "Dispositivos pareados removidos"
        }
    }

    func requestConnect(pcId: String) {
        secLock.lock()
        pendingConnectPcId = pcId
        pendingConnectExpires = Date().addingTimeInterval(18)
        let name = seenPcs[pcId]?.pcName ?? "PC"
        secLock.unlock()
        DispatchQueue.main.async {
            self.pendingConnectPcId = pcId
            self.statusMessage = "Solicitando conexão de \(name)..."
        }
    }

    func sendControl(_ line: String) {
        guard let conn = activeControlConn else { return }
        let data = Data((line.hasSuffix("\n") ? line : line + "\n").utf8)
        conn.send(content: data, completion: .idempotent)
    }

    func sendTouch(action: Character, slot: Int, normX: CGFloat, normY: CGFloat) {
        let x = min(max(normX, 0), 1)
        let y = min(max(normY, 0), 1)
        sendControl(String(format: "TCH %c %d %.4f %.4f", action.asciiValue ?? 85, slot, x, y))
    }

    func sendPen(action: Character, normX: CGFloat, normY: CGFloat, pressure: CGFloat, tiltX: Int, tiltY: Int, flags: Int) {
        let x = min(max(normX, 0), 1)
        let y = min(max(normY, 0), 1)
        let p = min(max(pressure, 0), 1)
        sendControl(String(format: "PEN %c %.4f %.4f %.3f %d %d %d", action.asciiValue ?? 85, x, y, p, tiltX, tiltY, flags))
    }

    func sendToggleWindowsKeyboard() {
        sendControl("OSK toggle")
    }

    func disconnectActive() {
        activeMediaConn?.cancel()
        activeControlConn?.cancel()
        activeMediaConn = nil
        activeControlConn = nil
        DispatchQueue.main.async {
            self.isConnected = false
            UIApplication.shared.isIdleTimerDisabled = false
            self.statusMessage = "Aguardando LumaDesk no PC..."
        }
    }

    // MARK: - Control Server (TCP :47999)
    private func startControlListener() {
        do {
            let params = NWParameters.tcp
            params.allowLocalEndpointReuse = true
            let listener = try NWListener(using: params, on: NWEndpoint.Port(rawValue: LumaFrameProtocol.defaultControlPort)!)
            listener.newConnectionHandler = { [weak self] conn in
                self?.handleControlConnection(conn)
            }
            listener.start(queue: queue)
            controlListener = listener
        } catch {
            DispatchQueue.main.async { self.statusMessage = "Erro TCP :47999: \(error.localizedDescription)" }
        }
    }

    private func handleControlConnection(_ conn: NWConnection) {
        conn.start(queue: queue)
        let peerIp = extractIp(conn.endpoint)
        let serverNonce = LumaAuth.generateRandomHex(byteCount: 16)

        // Lê primeira linha para distinguir WHOIS de sessão de controle
        receiveLine(conn: conn, buffer: Data()) { [weak self] firstLine, remainder in
            guard let self else { conn.cancel(); return }
            let trimmed = firstLine.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed == "WHOIS" || trimmed.hasPrefix("WHOIS|") {
                let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
                if parts.count >= 3, !parts[1].isEmpty, !peerIp.isEmpty {
                    self.recordPcSeen(pcId: parts[1], pcName: parts[2], ip: peerIp)
                }
                let reply = self.buildWhoisReply() + "\n"
                conn.send(content: Data(reply.utf8), completion: .contentProcessed { _ in
                    conn.cancel()
                })
                return
            }

            // Envia CHALLENGE obrigatório antes de aceitar controle
            let challenge = "CHALLENGE \(self.tabletId) \(serverNonce)\n"
            conn.send(content: Data(challenge.utf8), completion: .idempotent)
            let initialPending = (trimmed.isEmpty || trimmed.hasPrefix("HELLO")) ? nil : trimmed
            self.runControlAuthLoop(conn: conn, peerIp: peerIp, serverNonce: serverNonce, pendingLine: initialPending, buffer: remainder)
        }
    }

    private func runControlAuthLoop(conn: NWConnection, peerIp: String, serverNonce: String, pendingLine: String?, buffer: Data) {
        let handleLine: (String, Data) -> Void = { [weak self] line, rest in
            guard let self else { conn.cancel(); return }
            let clean = line.trimmingCharacters(in: .whitespacesAndNewlines)
            if clean.isEmpty || clean.hasPrefix("HELLO") {
                self.runControlAuthLoop(conn: conn, peerIp: peerIp, serverNonce: serverNonce, pendingLine: nil, buffer: rest)
                return
            }
            let parts = clean.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
            if parts[0] == "AUTH", parts.count >= 4 {
                if let token = self.verifyAuth(clientId: parts[1], pcName: parts[2], serverNonce: serverNonce, proofHex: parts[3], peerIp: peerIp) {
                    conn.send(content: Data("AUTH_OK \(token)\n".utf8), completion: .idempotent)
                    self.promoteAuthenticatedControl(conn: conn, token: token, buffer: rest)
                } else {
                    conn.send(content: Data("AUTH_NEED_PIN\n".utf8), completion: .idempotent)
                    self.runControlAuthLoop(conn: conn, peerIp: peerIp, serverNonce: serverNonce, pendingLine: nil, buffer: rest)
                }
            } else if parts[0] == "PAIR", parts.count >= 6 {
                let outcome = self.verifyPair(clientId: parts[1], pcName: parts[2], serverNonce: serverNonce, clientNonce: parts[3], proofHex: parts[4], remember: parts[5] == "1", peerIp: peerIp)
                switch outcome {
                case .ok(let token):
                    conn.send(content: Data("AUTH_OK \(token)\n".utf8), completion: .idempotent)
                    self.promoteAuthenticatedControl(conn: conn, token: token, buffer: rest)
                case .badPin:
                    conn.send(content: Data("AUTH_ERR BAD_PIN\n".utf8), completion: .idempotent)
                    self.runControlAuthLoop(conn: conn, peerIp: peerIp, serverNonce: serverNonce, pendingLine: nil, buffer: rest)
                case .locked(let sec):
                    conn.send(content: Data("AUTH_ERR LOCKED \(sec)\n".utf8), completion: .contentProcessed { _ in conn.cancel() })
                }
            } else {
                conn.send(content: Data("AUTH_NEED_PIN\n".utf8), completion: .idempotent)
                self.runControlAuthLoop(conn: conn, peerIp: peerIp, serverNonce: serverNonce, pendingLine: nil, buffer: rest)
            }
        }

        if let pendingLine {
            handleLine(pendingLine, buffer)
        } else {
            receiveLine(conn: conn, buffer: buffer, onLine: handleLine)
        }
    }

    private func promoteAuthenticatedControl(conn: NWConnection, token: String, buffer: Data) {
        if let prev = activeControlConn, prev !== conn {
            prev.cancel()
        }
        activeControlConn = conn
        readAuthenticatedControl(conn: conn, buffer: buffer)
    }

    private func readAuthenticatedControl(conn: NWConnection, buffer: Data) {
        receiveLine(conn: conn, buffer: buffer) { [weak self] line, rest in
            guard let self, self.activeControlConn === conn else { return }
            let parts = line.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: " ").map(String.init)
            if parts.first == "PING", parts.count >= 2 {
                self.sendControl("PONG \(parts[1])")
            }
            self.readAuthenticatedControl(conn: conn, buffer: rest)
        }
    }

    // MARK: - Media Server (TCP :47989)
    private func startMediaListener() {
        do {
            let params = NWParameters.tcp
            params.allowLocalEndpointReuse = true
            let listener = try NWListener(using: params, on: NWEndpoint.Port(rawValue: LumaFrameProtocol.defaultMediaPort)!)
            listener.newConnectionHandler = { [weak self] conn in
                self?.handleMediaConnection(conn)
            }
            listener.start(queue: queue)
            mediaListener = listener
        } catch {
            DispatchQueue.main.async { self.statusMessage = "Erro TCP :47989: \(error.localizedDescription)" }
        }
    }

    private func handleMediaConnection(_ conn: NWConnection) {
        conn.start(queue: queue)
        let peerIp = extractIp(conn.endpoint)

        // Exige TYPE_AUTH como primeiro pacote antes de aceitar vídeo
        readExact(conn: conn, length: LumaFrameProtocol.headerSize, buffer: Data()) { [weak self] hdrData, rest in
            guard let self, let hdr = LumaFrameProtocol.parseHeader(hdrData),
                  hdr.type == LumaFrameProtocol.typeAuth, hdr.length >= 16, hdr.length <= 128 else {
                conn.cancel()
                return
            }
            self.readExact(conn: conn, length: hdr.length, buffer: rest) { payload, rest2 in
                let token = String(data: payload, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                guard self.validateMediaToken(token: token, peerIp: peerIp) else {
                    conn.cancel()
                    return
                }
                if let prev = self.activeMediaConn, prev !== conn { prev.cancel() }
                self.activeMediaConn = conn
                DispatchQueue.main.async {
                    self.isConnected = true
                    self.pendingConnectPcId = ""
                    UIApplication.shared.isIdleTimerDisabled = true
                    self.statusMessage = "Conectado a \(peerIp)"
                }
                self.readMediaFrames(conn: conn, buffer: rest2)
            }
        }
    }

    private func readMediaFrames(conn: NWConnection, buffer: Data) {
        readExact(conn: conn, length: LumaFrameProtocol.headerSize, buffer: buffer) { [weak self] hdrData, rest in
            guard let self, let hdr = LumaFrameProtocol.parseHeader(hdrData) else {
                self?.handleMediaClosed(conn)
                return
            }
            if hdr.length == 0 {
                self.readMediaFrames(conn: conn, buffer: rest)
                return
            }
            self.readExact(conn: conn, length: hdr.length, buffer: rest) { payload, rest2 in
                switch hdr.type {
                case LumaFrameProtocol.typeStreamConfig:
                    if let txt = String(data: payload, encoding: .utf8),
                       let cfg = LumaFrameProtocol.StreamConfig.parse(txt) {
                        self.renderer.reset(isHevc: cfg.isHevc)
                    }
                case LumaFrameProtocol.typeVideoConfig:
                    self.renderer.submitConfig(payload, isHevc: hdr.isHevc)
                case LumaFrameProtocol.typeVideoFrame:
                    self.renderer.submitFrame(payload, ptsUs: hdr.ptsUs, isKeyframe: hdr.isKeyframe, isHevc: hdr.isHevc)
                default:
                    break
                }
                self.readMediaFrames(conn: conn, buffer: rest2)
            }
        }
    }

    private func handleMediaClosed(_ conn: NWConnection) {
        conn.cancel()
        if activeMediaConn === conn {
            activeMediaConn = nil
            DispatchQueue.main.async {
                self.isConnected = false
                UIApplication.shared.isIdleTimerDisabled = false
                self.statusMessage = self.isListening ? "Aguardando LumaDesk no PC..." : "Pausado"
            }
        }
    }

    // MARK: - UDP Discovery (:47997)
    private func startDiscoveryListener() {
        do {
            let params = NWParameters.udp
            params.allowLocalEndpointReuse = true
            let listener = try NWListener(using: params, on: NWEndpoint.Port(rawValue: LumaFrameProtocol.defaultDiscoveryPort)!)
            listener.newConnectionHandler = { [weak self] conn in
                conn.start(queue: self?.queue ?? .global())
                conn.receiveMessage { data, _, _, _ in
                    guard let self, let data,
                          let text = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) else {
                        conn.cancel()
                        return
                    }
                    if text == LumaFrameProtocol.discoverRequest || text.hasPrefix("\(LumaFrameProtocol.discoverRequest)|") {
                        let peerIp = self.extractIp(conn.endpoint)
                        let parts = text.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
                        if parts.count >= 3, !parts[1].isEmpty, !peerIp.isEmpty {
                            self.recordPcSeen(pcId: parts[1], pcName: parts[2], ip: peerIp)
                        }
                        let reply = self.buildUdpDiscoverReply()
                        conn.send(content: Data(reply.utf8), completion: .contentProcessed { _ in conn.cancel() })
                    } else {
                        conn.cancel()
                    }
                }
            }
            listener.start(queue: queue)
            discoveryListener = listener
        } catch { }
    }

    // MARK: - Security & Helpers
    private enum PairResult { case ok(String), badPin, locked(Int) }

    private func loadSecurityState() {
        let ud = UserDefaults.standard
        if let id = ud.string(forKey: "lumadesk_tablet_id"), id.count >= 8 {
            tabletId = id
        } else {
            tabletId = LumaAuth.generateRandomHex(byteCount: 8)
            ud.set(tabletId, forKey: "lumadesk_tablet_id")
        }
        if let saved = ud.dictionary(forKey: "lumadesk_trusted_pcs") as? [String: String] {
            trustedSecrets = saved
        }
        pairingPin = LumaAuth.generatePin6()
        trustedCount = trustedSecrets.count
    }

    private func verifyAuth(clientId: String, pcName: String, serverNonce: String, proofHex: String, peerIp: String) -> String? {
        recordPcSeen(pcId: clientId, pcName: pcName, ip: peerIp)
        secLock.lock()
        defer { secLock.unlock() }
        guard let secret = trustedSecrets[clientId] else { return nil }
        let expected = LumaAuth.computeAuthProof(sharedSecretHex: secret, clientId: clientId, tabletId: tabletId, serverNonceHex: serverNonce)
        guard LumaAuth.fixedTimeEqualsHex(expected, proofHex) else { return nil }
        let token = LumaAuth.generateRandomHex(byteCount: 16)
        activeSessionToken = token
        activeSessionIp = peerIp
        pendingConnectExpires = .distantPast
        return token
    }

    private func verifyPair(clientId: String, pcName: String, serverNonce: String, clientNonce: String, proofHex: String, remember: Bool, peerIp: String) -> PairResult {
        recordPcSeen(pcId: clientId, pcName: pcName, ip: peerIp)
        let now = Date()
        secLock.lock()
        if now < lockedUntil {
            let wait = max(1, Int(lockedUntil.timeIntervalSince(now)))
            secLock.unlock()
            return .locked(wait)
        }
        let pinKey = LumaAuth.derivePinKey(pin: pairingPin, tabletId: tabletId, serverNonceHex: serverNonce)
        let expected = LumaAuth.computePairProof(pinKey: pinKey, clientId: clientId, clientNonceHex: clientNonce)
        if !LumaAuth.fixedTimeEqualsHex(expected, proofHex) {
            failedAttempts += 1
            if failedAttempts >= 5 {
                failedAttempts = 0
                lockedUntil = now.addingTimeInterval(10)
                let nextPin = LumaAuth.generatePin6()
                secLock.unlock()
                DispatchQueue.main.async { self.pairingPin = nextPin }
                return .locked(10)
            }
            secLock.unlock()
            return .badPin
        }

        failedAttempts = 0
        if remember {
            let secret = LumaAuth.deriveSharedSecretHex(pinKey: pinKey, clientId: clientId, tabletId: tabletId, serverNonceHex: serverNonce, clientNonceHex: clientNonce)
            trustedSecrets[clientId] = secret
            UserDefaults.standard.set(trustedSecrets, forKey: "lumadesk_trusted_pcs")
        }
        let nextPin = LumaAuth.generatePin6()
        let token = LumaAuth.generateRandomHex(byteCount: 16)
        let count = trustedSecrets.count
        activeSessionToken = token
        activeSessionIp = peerIp
        pendingConnectExpires = .distantPast
        secLock.unlock()

        DispatchQueue.main.async {
            self.pairingPin = nextPin
            self.trustedCount = count
            self.pendingConnectPcId = ""
        }
        pruneAndPublishPcs()
        return .ok(token)
    }

    private func validateMediaToken(token: String, peerIp: String) -> Bool {
        secLock.lock()
        defer { secLock.unlock() }
        guard let expected = activeSessionToken, let expectedIp = activeSessionIp else { return false }
        return expectedIp == peerIp && LumaAuth.fixedTimeEqualsHex(expected, token)
    }

    private func activeConnectRequestPcId() -> String {
        secLock.lock()
        defer { secLock.unlock() }
        if Date() > pendingConnectExpires { return "" }
        return pendingConnectPcId
    }

    private func deviceScreenString() -> String {
        let bounds = UIScreen.main.nativeBounds
        let w = Int(max(bounds.width, bounds.height))
        let h = Int(min(bounds.width, bounds.height))
        return "\(w)x\(h)"
    }

    private func deviceFriendlyName() -> String {
        LumaAuth.sanitizeField(UIDevice.current.name, fallback: "iPad", maxLen: 36)
    }

    private func buildWhoisReply() -> String {
        "LUMADESK_WHOIS_OK|\(deviceFriendlyName())|\(LumaFrameProtocol.defaultMediaPort)|\(deviceScreenString())|1|\(tabletId)|\(activeConnectRequestPcId())"
    }

    private func buildUdpDiscoverReply() -> String {
        [
            LumaFrameProtocol.discoverResponsePrefix,
            deviceFriendlyName(),
            "\(LumaFrameProtocol.defaultMediaPort)",
            "\(LumaFrameProtocol.defaultControlPort)",
            deviceScreenString(),
            "1",
            tabletId,
            activeConnectRequestPcId()
        ].joined(separator: "|")
    }

    private func recordPcSeen(pcId: String, pcName: String, ip: String) {
        let cid = LumaAuth.sanitizeField(pcId, fallback: "pc", maxLen: 32)
        let cname = LumaAuth.sanitizeField(pcName, fallback: "PC", maxLen: 40)
        secLock.lock()
        let trusted = trustedSecrets[cid] != nil
        seenPcs[cid] = DiscoveredPC(pcId: cid, pcName: cname, ip: ip, isTrusted: trusted, lastSeen: Date())
        secLock.unlock()
        pruneAndPublishPcs()
    }

    private func pruneAndPublishPcs() {
        let cutoff = Date().addingTimeInterval(-12)
        secLock.lock()
        seenPcs = seenPcs.filter { $0.value.lastSeen > cutoff }
        let sorted = seenPcs.values.sorted { ($0.isTrusted ? 0 : 1, $0.pcName) < ($1.isTrusted ? 0 : 1, $1.pcName) }
        secLock.unlock()
        DispatchQueue.main.async {
            if self.discoveredPcs != sorted { self.discoveredPcs = sorted }
        }
    }

    private func receiveLine(conn: NWConnection, buffer: Data, onLine: @escaping (String, Data) -> Void) {
        if let nl = buffer.firstIndex(of: 0x0A) {
            let lineData = buffer[buffer.startIndex..<nl]
            let rest = Data(buffer[buffer.index(after: nl)...])
            let str = String(data: lineData, encoding: .utf8) ?? ""
            onLine(str, rest)
            return
        }
        conn.receive(minimumIncompleteLength: 1, maximumLength: 2048) { [weak self] data, _, isComplete, error in
            guard let self, error == nil, let data, !data.isEmpty else {
                if !isComplete { conn.cancel() }
                return
            }
            var next = buffer
            next.append(data)
            self.receiveLine(conn: conn, buffer: next, onLine: onLine)
        }
    }

    private func readExact(conn: NWConnection, length: Int, buffer: Data, onDone: @escaping (Data, Data) -> Void) {
        if buffer.count >= length {
            let chunk = Data(buffer.prefix(length))
            let rest = Data(buffer.dropFirst(length))
            onDone(chunk, rest)
            return
        }
        let needed = length - buffer.count
        conn.receive(minimumIncompleteLength: min(needed, 65536), maximumLength: max(needed, 65536)) { [weak self] data, _, _, error in
            guard let self, error == nil, let data, !data.isEmpty else {
                conn.cancel()
                return
            }
            var next = buffer
            next.append(data)
            self.readExact(conn: conn, length: length, buffer: next, onDone: onDone)
        }
    }

    private func extractIp(_ endpoint: NWEndpoint) -> String {
        if case let .hostPort(host, _) = endpoint {
            let raw = "\(host)"
            return raw.components(separatedBy: "%").first?.replacingOccurrences(of: "::ffff:", with: "") ?? raw
        }
        return ""
    }

    private func refreshLocalIps() {
        var ips: [String] = []
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        if getifaddrs(&ifaddr) == 0, let first = ifaddr {
            var ptr: UnsafeMutablePointer<ifaddrs>? = first
            while let cur = ptr {
                let flags = Int32(cur.pointee.ifa_flags)
                if (flags & (IFF_UP | IFF_RUNNING)) == (IFF_UP | IFF_RUNNING),
                   (flags & IFF_LOOPBACK) == 0,
                   cur.pointee.ifa_addr.pointee.sa_family == UInt8(AF_INET) {
                    var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                    if getnameinfo(cur.pointee.ifa_addr, socklen_t(cur.pointee.ifa_addr.pointee.sa_len),
                                   &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 {
                        let ip = String(cString: host)
                        if !ip.isEmpty && !ips.contains(ip) { ips.append(ip) }
                    }
                }
                ptr = cur.pointee.ifa_next
            }
            freeifaddrs(first)
        }
        DispatchQueue.main.async { self.localIps = ips }
    }

    private func checkForGitHubUpdate() {
        guard let url = URL(string: "https://api.github.com/repos/thunflan/lumadesk/releases/latest") else { return }
        var req = URLRequest(url: url)
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0.0"
        req.setValue("LumaDesk-iOS/\(current)", forHTTPHeaderField: "User-Agent")

        URLSession.shared.dataTask(with: req) { [weak self] data, _, _ in
            guard let data,
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let tag = obj["tag_name"] as? String,
                  let html = obj["html_url"] as? String,
                  let releaseUrl = URL(string: html) else { return }
            let latest = tag.trimmingCharacters(in: CharacterSet(charactersIn: "vV"))
            if latest.compare(current, options: .numeric) == .orderedDescending {
                DispatchQueue.main.async {
                    self?.availableUpdate = IosReleaseInfo(currentVersion: current, latestVersion: latest, releaseUrl: releaseUrl)
                }
            }
        }.resume()
    }
}
