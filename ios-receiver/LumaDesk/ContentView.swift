import SwiftUI

private enum Obsidian {
    static let bgCanvas = Color(red: 0.043, green: 0.059, blue: 0.090)
    static let bgSurface = Color(red: 0.067, green: 0.090, blue: 0.137)
    static let bgElevated = Color(red: 0.094, green: 0.125, blue: 0.188)
    static let border = Color(red: 0.165, green: 0.212, blue: 0.298)
    static let accent = Color(red: 0.133, green: 0.827, blue: 0.933)
    static let accentSoft = Color(red: 0.067, green: 0.165, blue: 0.212)
    static let textPrimary = Color(red: 0.953, green: 0.965, blue: 0.980)
    static let textSecondary = Color(red: 0.580, green: 0.639, blue: 0.722)
    static let success = Color(red: 0.204, green: 0.827, blue: 0.600)
    static let danger = Color(red: 0.973, green: 0.443, blue: 0.443)
}

struct ContentView: View {
    @StateObject private var session = LumaReceiverSession()
    @State private var showHud = false

    var body: some View {
        Group {
            if session.isConnected {
                ProjectionView(session: session, showHud: $showHud)
            } else {
                StandbyView(session: session)
            }
        }
        .preferredColorScheme(.dark)
        .onAppear { session.start() }
    }
}

private struct StandbyView: View {
    @ObservedObject var session: LumaReceiverSession
    @ObservedObject private var l10n = L10n.shared
    @Environment(\.openURL) private var openURL

    private var formattedPin: String {
        let p = session.pairingPin
        guard p.count == 6 else { return p.isEmpty ? "------" : p }
        return "\(p.prefix(3)) \(p.suffix(3))"
    }

    private var langShort: String {
        L10n.options.first(where: { $0.code == l10n.selectedCode })?.shortLabel ?? "AUTO"
    }

    var body: some View {
        ZStack {
            Obsidian.bgCanvas.ignoresSafeArea()
            RadialGradient(
                colors: [Obsidian.accent.opacity(0.10), .clear],
                center: .center,
                startRadius: 20,
                endRadius: 420
            )
            .ignoresSafeArea()

            ScrollView {
                VStack(spacing: 16) {
                    // Header
                    HStack {
                        HStack(spacing: 10) {
                            Image(systemName: "display.2")
                                .foregroundColor(Obsidian.accent)
                                .padding(8)
                                .background(Obsidian.accentSoft)
                                .clipShape(RoundedRectangle(cornerRadius: 10))
                            Text("LumaDesk")
                                .font(.title3.weight(.semibold))
                                .foregroundColor(Obsidian.textPrimary)
                            Text("iOS • Zero-Admin")
                                .font(.caption2.weight(.medium))
                                .foregroundColor(Obsidian.textSecondary)
                                .padding(.horizontal, 8)
                                .padding(.vertical, 4)
                                .background(Obsidian.bgElevated)
                                .clipShape(Capsule())
                        }
                        Spacer()
                        HStack(spacing: 8) {
                            Button("🌐 \(langShort)") { l10n.cycle() }
                                .font(.caption.weight(.medium))
                                .foregroundColor(Obsidian.textSecondary)
                                .padding(.horizontal, 10)
                                .padding(.vertical, 5)
                                .background(Obsidian.bgElevated)
                                .clipShape(Capsule())

                            HStack(spacing: 6) {
                                Circle()
                                    .fill(session.isListening ? Obsidian.success : Color.orange)
                                    .frame(width: 8, height: 8)
                                Text(session.isListening ? l10n.t("ready") : l10n.t("paused"))
                                    .font(.caption.weight(.medium))
                                    .foregroundColor(Obsidian.textPrimary)
                            }
                            .padding(.horizontal, 10)
                            .padding(.vertical, 5)
                            .background(Obsidian.bgSurface)
                            .clipShape(Capsule())
                        }
                    }

                    // Banner de atualização disponível
                    if let upd = session.availableUpdate {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("\(l10n.t("update_avail")) (v\(upd.latestVersion))")
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundColor(Obsidian.accent)
                                Text("v\(upd.currentVersion) → v\(upd.latestVersion)")
                                    .font(.caption)
                                    .foregroundColor(Obsidian.textSecondary)
                            }
                            Spacer()
                            Button(l10n.t("download")) { openURL(upd.releaseUrl) }
                                .font(.caption.weight(.semibold))
                                .padding(.horizontal, 14)
                                .padding(.vertical, 7)
                                .background(Obsidian.accent)
                                .foregroundColor(Obsidian.bgCanvas)
                                .clipShape(RoundedRectangle(cornerRadius: 10))
                        }
                        .padding(14)
                        .background(Obsidian.accentSoft)
                        .overlay(RoundedRectangle(cornerRadius: 14).stroke(Obsidian.accent.opacity(0.5), lineWidth: 1))
                        .clipShape(RoundedRectangle(cornerRadius: 14))
                    }

                    // Card principal
                    VStack(spacing: 16) {
                        VStack(spacing: 4) {
                            Text(session.isListening ? l10n.t("waiting_pc") : l10n.t("receiver_paused"))
                                .font(.title3.weight(.semibold))
                                .foregroundColor(Obsidian.textPrimary)
                            Text(session.statusMessage)
                                .font(.caption)
                                .foregroundColor(Obsidian.textSecondary)
                        }

                        // Bloco de PIN
                        HStack {
                            VStack(alignment: .leading, spacing: 3) {
                                Text(l10n.t("pin_header"))
                                    .font(.system(size: 10, weight: .semibold))
                                    .foregroundColor(Obsidian.textSecondary)
                                Text(formattedPin)
                                    .font(.system(size: 26, weight: .bold, design: .monospaced))
                                    .foregroundColor(Obsidian.accent)
                            }
                            Spacer()
                            HStack(spacing: 8) {
                                Button(l10n.t("new_pin")) { session.regeneratePin() }
                                    .font(.caption.weight(.medium))
                                    .padding(.horizontal, 12)
                                    .padding(.vertical, 7)
                                    .background(Obsidian.bgSurface)
                                    .foregroundColor(Obsidian.textSecondary)
                                    .clipShape(RoundedRectangle(cornerRadius: 10))
                                if session.trustedCount > 0 {
                                    Button("\(l10n.t("forget")) (\(session.trustedCount))") { session.clearTrustedPcs() }
                                        .font(.caption.weight(.medium))
                                        .padding(.horizontal, 12)
                                        .padding(.vertical, 7)
                                        .background(Obsidian.danger.opacity(0.18))
                                        .foregroundColor(Obsidian.danger)
                                        .clipShape(RoundedRectangle(cornerRadius: 10))
                                }
                            }
                        }
                        .padding(14)
                        .background(Obsidian.bgElevated)
                        .overlay(RoundedRectangle(cornerRadius: 14).stroke(Obsidian.accent.opacity(0.35), lineWidth: 1))
                        .clipShape(RoundedRectangle(cornerRadius: 14))

                        // PCs descobertos na rede
                        if !session.discoveredPcs.isEmpty {
                            VStack(alignment: .leading, spacing: 8) {
                                Text(l10n.t("pcs_on_net"))
                                    .font(.system(size: 10.5, weight: .semibold))
                                    .foregroundColor(Obsidian.textSecondary)
                                ForEach(session.discoveredPcs) { pc in
                                    HStack {
                                        VStack(alignment: .leading, spacing: 2) {
                                            HStack(spacing: 6) {
                                                Text(pc.pcName)
                                                    .font(.subheadline.weight(.semibold))
                                                    .foregroundColor(Obsidian.textPrimary)
                                                Text(pc.isTrusted ? l10n.t("paired") : l10n.t("new_dev"))
                                                    .font(.caption2.weight(.medium))
                                                    .foregroundColor(pc.isTrusted ? Obsidian.success : Obsidian.textSecondary)
                                                    .padding(.horizontal, 7)
                                                    .padding(.vertical, 2)
                                                    .background(Obsidian.bgSurface)
                                                    .clipShape(Capsule())
                                            }
                                            Text(pc.ip)
                                                .font(.caption.monospaced())
                                                .foregroundColor(Obsidian.textSecondary)
                                        }
                                        Spacer()
                                        Button(session.pendingConnectPcId == pc.pcId ? l10n.t("connecting") : l10n.t("connect")) {
                                            session.requestConnect(pcId: pc.pcId)
                                        }
                                        .disabled(session.pendingConnectPcId == pc.pcId)
                                        .font(.caption.weight(.semibold))
                                        .padding(.horizontal, 14)
                                        .padding(.vertical, 7)
                                        .background(Obsidian.accent)
                                        .foregroundColor(Obsidian.bgCanvas)
                                        .clipShape(RoundedRectangle(cornerRadius: 10))
                                    }
                                    .padding(12)
                                    .background(pc.isTrusted ? Obsidian.accentSoft : Obsidian.bgElevated)
                                    .clipShape(RoundedRectangle(cornerRadius: 12))
                                }
                            }
                        }

                        // Endereços IP do dispositivo
                        VStack(alignment: .leading, spacing: 8) {
                            Text(l10n.t("device_addr"))
                                .font(.system(size: 10.5, weight: .semibold))
                                .foregroundColor(Obsidian.textSecondary)
                            if session.localIps.isEmpty {
                                Text(l10n.t("connect_wifi"))
                                    .font(.caption)
                                    .foregroundColor(Obsidian.textSecondary)
                            } else {
                                ForEach(session.localIps, id: \.self) { ip in
                                    HStack {
                                        Image(systemName: "wifi")
                                            .foregroundColor(Obsidian.accent)
                                        Text(ip)
                                            .font(.subheadline.weight(.semibold).monospaced())
                                            .foregroundColor(Obsidian.textPrimary)
                                        Spacer()
                                        Text(":47989")
                                            .font(.caption2.monospaced())
                                            .foregroundColor(Obsidian.textSecondary)
                                    }
                                    .padding(12)
                                    .background(Obsidian.bgElevated)
                                    .clipShape(RoundedRectangle(cornerRadius: 12))
                                }
                            }
                        }

                        // Pausar / Ativar
                        Button(session.isListening ? l10n.t("pause_btn") : l10n.t("start_btn")) {
                            if session.isListening { session.stop() } else { session.start() }
                        }
                        .font(.subheadline.weight(.semibold))
                        .padding(.horizontal, 22)
                        .padding(.vertical, 10)
                        .background(session.isListening ? Obsidian.bgElevated : Obsidian.accent)
                        .foregroundColor(session.isListening ? Obsidian.textSecondary : Obsidian.bgCanvas)
                        .clipShape(RoundedRectangle(cornerRadius: 12))
                    }
                    .padding(22)
                    .background(Obsidian.bgSurface)
                    .overlay(RoundedRectangle(cornerRadius: 20).stroke(Obsidian.border, lineWidth: 1))
                    .clipShape(RoundedRectangle(cornerRadius: 20))
                }
                .frame(maxWidth: 560)
                .padding(24)
            }
        }
    }
}

private struct ProjectionView: View {
    @ObservedObject var session: LumaReceiverSession
    @ObservedObject private var l10n = L10n.shared
    @Binding var showHud: Bool

    var body: some View {
        ZStack(alignment: .trailing) {
            VideoTouchSurface(session: session)
                .ignoresSafeArea()

            // Alça lateral discreta
            if !showHud {
                Capsule()
                    .fill(Color.white.opacity(0.32))
                    .frame(width: 5, height: 56)
                    .padding(.trailing, 6)
                    .contentShape(Rectangle().inset(by: -16))
                    .onTapGesture { withAnimation { showHud = true } }
            }

            if showHud {
                Color.black.opacity(0.35)
                    .ignoresSafeArea()
                    .onTapGesture { withAnimation { showHud = false } }

                VStack(alignment: .leading, spacing: 14) {
                    HStack {
                        Text("LumaDesk")
                            .font(.headline)
                            .foregroundColor(Obsidian.textPrimary)
                        Spacer()
                        Button { withAnimation { showHud = false } } label: {
                            Image(systemName: "xmark")
                                .foregroundColor(Obsidian.textSecondary)
                                .padding(8)
                                .background(Obsidian.bgElevated)
                                .clipShape(RoundedRectangle(cornerRadius: 8))
                        }
                    }

                    Button {
                        session.fillScreen.toggle()
                    } label: {
                        Label(session.fillScreen ? l10n.t("fill") : l10n.t("fit"), systemImage: "aspectratio")
                            .frame(maxWidth: .infinity)
                            .padding(10)
                            .background(Obsidian.bgElevated)
                            .foregroundColor(Obsidian.textPrimary)
                            .clipShape(RoundedRectangle(cornerRadius: 10))
                    }

                    Button {
                        session.sendToggleWindowsKeyboard()
                        withAnimation { showHud = false }
                    } label: {
                        Label(l10n.t("pc_kb"), systemImage: "keyboard")
                            .frame(maxWidth: .infinity)
                            .padding(10)
                            .background(Obsidian.bgElevated)
                            .foregroundColor(Obsidian.accent)
                            .clipShape(RoundedRectangle(cornerRadius: 10))
                    }

                    Spacer()

                    Button {
                        showHud = false
                        session.disconnectActive()
                    } label: {
                        Label(l10n.t("disconnect"), systemImage: "power")
                            .frame(maxWidth: .infinity)
                            .padding(11)
                            .background(Obsidian.danger.opacity(0.2))
                            .foregroundColor(Obsidian.danger)
                            .clipShape(RoundedRectangle(cornerRadius: 12))
                    }
                }
                .padding(16)
                .frame(width: 260)
                .background(Obsidian.bgSurface.opacity(0.95))
                .overlay(RoundedRectangle(cornerRadius: 18).stroke(Obsidian.border, lineWidth: 1))
                .clipShape(RoundedRectangle(cornerRadius: 18))
                .padding(14)
            }
        }
        .statusBarHidden(true)
    }
}
