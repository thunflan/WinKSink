package com.lumadesk.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.util.DisplayMetrics
import android.view.Surface
import android.view.WindowManager
import com.lumadesk.MainActivity
import com.lumadesk.media.LowLatencyAudioPlayer
import com.lumadesk.media.LowLatencyVideoDecoder
import com.lumadesk.network.ControlChannelServer
import com.lumadesk.network.DiscoveryResponder
import com.lumadesk.network.LumaStreamServer
import com.lumadesk.network.NetworkAddresses
import com.lumadesk.network.NetworkEndpoint
import com.lumadesk.network.SyncSettings
import com.lumadesk.protocol.LumaFrameProtocol
import com.lumadesk.stats.StreamMetrics
import com.lumadesk.stats.StreamStats
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

data class QualityPreset(
    val label: String,
    val bitrate: String,
    val scalePercent: Int
)

val QUALITY_PRESETS = listOf(
    QualityPreset("Baixa", "6M", 75),
    QualityPreset("Média", "10M", 85),
    QualityPreset("Alta", "14M", 100),
    QualityPreset("Ultra", "20M", 100)
)

enum class TouchMode(val label: String) {
    WINDOWS_TOUCH("Toque"),
    TRACKPAD("Trackpad"),
    DISABLED("Off")
}

data class DiscoveredPc(
    val pcId: String,
    val pcName: String,
    val ip: String,
    val isTrusted: Boolean,
    val lastSeenMs: Long
)

data class LumaSessionState(
    val isListening: Boolean = false,
    val isConnected: Boolean = false,
    val isReconnecting: Boolean = false,
    val connectedHost: String = "",
    val statusMessage: String = "Pronto para conectar",
    val endpoints: List<NetworkEndpoint> = emptyList(),
    val discoveredPcs: List<DiscoveredPc> = emptyList(),
    val pairingPin: String = "",
    val trustedCount: Int = 0,
    val pendingConnectPcId: String = "",
    val qualityIndex: Int = 2, // Alta (14M / 100%)
    val targetFps: Int = 60,
    val latencyMode: Int = 0, // 0=Zero (Direto), 1=Equilibrado (Choreographer), 2=Estável
    val codec: String = "h264",
    val hevcSupported: Boolean = false,
    val audioEnabled: Boolean = false,
    val fitScreen: Boolean = false, // false = manter proporção original, true = preencher tela
    val touchMode: TouchMode = TouchMode.WINDOWS_TOUCH,
    val showShortcutBar: Boolean = false,
    val autoTouchKeyboard: Boolean = false
)

/**
 * Controlador de sessão mantido vivo pelo LumaSessionService para sobreviver
 * a rotações e trocas rápidas de aplicativo sem derrubar a conexão com o Windows.
 */
object LumaSessionController {
    private const val PREFS_NAME = "lumadesk_prefs"
    private const val RECONNECT_GRACE_MS = 5_000L
    private const val PC_EXPIRE_MS = 12_000L
    private const val CONNECT_REQ_TTL_MS = 18_000L
    private const val MAX_PIN_ATTEMPTS = 5
    private const val PIN_LOCKOUT_MS = 10_000L

    val metrics = StreamMetrics()
    private val audioPlayer = LowLatencyAudioPlayer()

    private val _state = MutableStateFlow(LumaSessionState())
    val state: StateFlow<LumaSessionState> = _state.asStateFlow()
    val stats: StateFlow<StreamStats> = metrics.stats

    private var appContext: Context? = null
    private var prefs: SharedPreferences? = null
    private var scope: CoroutineScope? = null

    private var streamServer: LumaStreamServer? = null
    private var udpReceiver: com.lumadesk.network.LumaUdpReceiver? = null
    private var controlServer: ControlChannelServer? = null
    private var discoveryResponder: DiscoveryResponder? = null
    private var lowLatencyWifiLock: WifiManager.WifiLock? = null
    private var multicastLock: WifiManager.MulticastLock? = null

    private var streamJob: Job? = null
    private var udpJob: Job? = null
    private var controlJob: Job? = null
    private var discoveryJob: Job? = null
    private var endpointPollJob: Job? = null
    private var reconnectGraceJob: Job? = null

    private val secLock = Any()
    private var tabletId: String = ""
    private var currentPin: String = ""
    private val trustedSecrets = HashMap<String, String>() // clientId -> secretHex
    private val seenPcs = HashMap<String, DiscoveredPc>()  // pcId -> DiscoveredPc
    private var pendingConnectPcId: String = ""
    private var pendingConnectExpiresMs: Long = 0L
    private var activeSessionToken: String? = null
    private var activeSessionIp: String? = null
    private var failedPinAttempts: Int = 0
    private var pinLockedUntilMs: Long = 0L

    fun init(context: Context) {
        if (appContext != null) return
        val ctx = context.applicationContext
        appContext = ctx
        val p = ctx.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        prefs = p

        synchronized(secLock) {
            tabletId = p.getString("tablet_id", null)?.takeIf { it.length >= 8 }
                ?: com.lumadesk.security.LumaAuth.generateRandomHex(8).also {
                    p.edit().putString("tablet_id", it).apply()
                }
            currentPin = com.lumadesk.security.LumaAuth.generatePin6()
            trustedSecrets.clear()
            val savedSet = p.getStringSet("trusted_clients", emptySet()) ?: emptySet()
            for (entry in savedSet) {
                val idx = entry.indexOf(':')
                if (idx > 0 && idx + 1 < entry.length) {
                    trustedSecrets[entry.substring(0, idx)] = entry.substring(idx + 1)
                }
            }
        }

        val hevcOk = LowLatencyVideoDecoder.isHardwareHevcSupported()
        val savedAudio = p.getBoolean("audio_enabled", false)
        val savedTouchOrdinal = p.getInt("touch_mode", TouchMode.WINDOWS_TOUCH.ordinal)
            .coerceIn(0, TouchMode.entries.lastIndex)

        audioPlayer.setEnabled(savedAudio)
        _state.value = LumaSessionState(
            endpoints = NetworkAddresses.listEndpoints(),
            pairingPin = currentPin,
            trustedCount = trustedSecrets.size,
            qualityIndex = p.getInt("quality_index", 2).coerceIn(0, QUALITY_PRESETS.lastIndex),
            targetFps = p.getInt("target_fps", 60),
            latencyMode = p.getInt("latency_mode", 0).coerceIn(0, 2),
            codec = p.getString("codec", "h264") ?: "h264",
            hevcSupported = hevcOk,
            audioEnabled = savedAudio,
            fitScreen = p.getBoolean("fit_screen", false),
            touchMode = TouchMode.entries[savedTouchOrdinal],
            showShortcutBar = p.getBoolean("show_shortcut_bar", false),
            autoTouchKeyboard = p.getBoolean("auto_touch_keyboard", false)
        )
    }

    fun regeneratePin() {
        val nextPin = synchronized(secLock) {
            failedPinAttempts = 0
            pinLockedUntilMs = 0L
            currentPin = com.lumadesk.security.LumaAuth.generatePin6()
            currentPin
        }
        _state.update { it.copy(pairingPin = nextPin) }
    }

    fun clearTrustedClients() {
        synchronized(secLock) {
            trustedSecrets.clear()
            prefs?.edit()?.putStringSet("trusted_clients", emptySet())?.apply()
            seenPcs.entries.forEach { e ->
                seenPcs[e.key] = e.value.copy(isTrusted = false)
            }
        }
        publishDiscoveredPcs()
        _state.update { it.copy(trustedCount = 0, statusMessage = "Dispositivos pareados removidos") }
    }

    fun requestConnectToPc(pcId: String) {
        synchronized(secLock) {
            pendingConnectPcId = pcId
            pendingConnectExpiresMs = System.currentTimeMillis() + CONNECT_REQ_TTL_MS
        }
        val pcName = synchronized(secLock) { seenPcs[pcId]?.pcName } ?: "PC"
        _state.update {
            it.copy(
                pendingConnectPcId = pcId,
                statusMessage = "Solicitando conexão de $pcName..."
            )
        }
    }

    private fun getActiveConnectRequestPcId(): String {
        synchronized(secLock) {
            if (pendingConnectPcId.isEmpty()) return ""
            if (System.currentTimeMillis() > pendingConnectExpiresMs) {
                pendingConnectPcId = ""
                _state.update { it.copy(pendingConnectPcId = "") }
                return ""
            }
            return pendingConnectPcId
        }
    }

    private fun recordPcSeen(pcId: String, pcName: String, ip: String) {
        val cleanId = com.lumadesk.security.LumaAuth.sanitizeField(pcId, "pc", 32)
        val cleanName = com.lumadesk.security.LumaAuth.sanitizeField(pcName, "Windows PC", 40)
        val now = System.currentTimeMillis()
        synchronized(secLock) {
            val trusted = trustedSecrets.containsKey(cleanId)
            seenPcs[cleanId] = DiscoveredPc(cleanId, cleanName, ip, trusted, now)
        }
        publishDiscoveredPcs()
    }

    private fun publishDiscoveredPcs() {
        val now = System.currentTimeMillis()
        val list = synchronized(secLock) {
            seenPcs.entries.removeAll { now - it.value.lastSeenMs > PC_EXPIRE_MS }
            seenPcs.values.sortedWith(compareByDescending<DiscoveredPc> { it.isTrusted }.thenBy { it.pcName })
        }
        _state.update { cur ->
            if (cur.discoveredPcs != list) cur.copy(discoveredPcs = list) else cur
        }
    }

    private fun saveTrustedLocked() {
        val encoded = trustedSecrets.entries.map { "${it.key}:${it.value}" }.toSet()
        prefs?.edit()?.putStringSet("trusted_clients", encoded)?.apply()
    }

    private fun handleVerifyAuth(
        clientId: String,
        pcName: String,
        serverNonce: String,
        proofHex: String,
        peerIp: String
    ): String? {
        recordPcSeen(clientId, pcName, peerIp)
        synchronized(secLock) {
            val secretHex = trustedSecrets[clientId] ?: return null
            val expected = com.lumadesk.security.LumaAuth.computeAuthProof(secretHex, clientId, tabletId, serverNonce)
            if (!com.lumadesk.security.LumaAuth.fixedTimeEqualsHex(expected, proofHex)) return null
            val token = com.lumadesk.security.LumaAuth.generateRandomHex(16)
            activeSessionToken = token
            activeSessionIp = peerIp
            pendingConnectPcId = ""
            udpReceiver?.setAllowedRemoteIp(peerIp)
            _state.update { it.copy(pendingConnectPcId = "") }
            return token
        }
    }

    private fun handleVerifyPair(
        clientId: String,
        pcName: String,
        serverNonce: String,
        clientNonce: String,
        proofHex: String,
        remember: Boolean,
        peerIp: String
    ): com.lumadesk.network.PairOutcome {
        recordPcSeen(clientId, pcName, peerIp)
        val now = System.currentTimeMillis()
        synchronized(secLock) {
            if (now < pinLockedUntilMs) {
                val waitSec = ((pinLockedUntilMs - now) / 1000L + 1L).toInt().coerceAtLeast(1)
                return com.lumadesk.network.PairOutcome.Locked(waitSec)
            }
            val pinKey = com.lumadesk.security.LumaAuth.derivePinKey(currentPin, tabletId, serverNonce)
            val expectedProof = com.lumadesk.security.LumaAuth.computePairProof(pinKey, clientId, clientNonce)
            if (!com.lumadesk.security.LumaAuth.fixedTimeEqualsHex(expectedProof, proofHex)) {
                failedPinAttempts++
                if (failedPinAttempts >= MAX_PIN_ATTEMPTS) {
                    failedPinAttempts = 0
                    pinLockedUntilMs = now + PIN_LOCKOUT_MS
                    currentPin = com.lumadesk.security.LumaAuth.generatePin6()
                    _state.update { it.copy(pairingPin = currentPin) }
                    return com.lumadesk.network.PairOutcome.Locked((PIN_LOCKOUT_MS / 1000L).toInt())
                }
                return com.lumadesk.network.PairOutcome.BadPin
            }

            failedPinAttempts = 0
            if (remember) {
                val sharedSecret = com.lumadesk.security.LumaAuth.deriveSharedSecretHex(
                    pinKey, clientId, tabletId, serverNonce, clientNonce
                )
                trustedSecrets[clientId] = sharedSecret
                saveTrustedLocked()
                seenPcs[clientId]?.let { seenPcs[clientId] = it.copy(isTrusted = true) }
            }
            // Gira o PIN após um pareamento bem-sucedido (one-time PIN)
            currentPin = com.lumadesk.security.LumaAuth.generatePin6()
            val token = com.lumadesk.security.LumaAuth.generateRandomHex(16)
            activeSessionToken = token
            activeSessionIp = peerIp
            pendingConnectPcId = ""
            udpReceiver?.setAllowedRemoteIp(peerIp)
            val count = trustedSecrets.size
            val newPin = currentPin
            _state.update { it.copy(pairingPin = newPin, trustedCount = count, pendingConnectPcId = "") }
            publishDiscoveredPcs()
            return com.lumadesk.network.PairOutcome.Ok(token)
        }
    }

    private fun validateMediaToken(token: String, peerIp: String): Boolean {
        synchronized(secLock) {
            val expected = activeSessionToken ?: return false
            val expectedIp = activeSessionIp ?: return false
            return expectedIp == peerIp && com.lumadesk.security.LumaAuth.fixedTimeEqualsHex(expected, token)
        }
    }

    private fun handleSessionClosed(token: String) {
        synchronized(secLock) {
            if (activeSessionToken == token) {
                activeSessionToken = null
                activeSessionIp = null
                udpReceiver?.setAllowedRemoteIp(null)
            }
        }
    }

    fun startListening(context: Context) {
        init(context)
        if (_state.value.isListening) return

        val ctx = context.applicationContext
        val s = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        scope = s

        acquireLowLatencyWifiLock(ctx)
        acquireMulticastLock(ctx)
        val eps = NetworkAddresses.listEndpoints()
        _state.update {
            it.copy(
                isListening = true,
                endpoints = eps,
                statusMessage = "Aguardando Windows..."
            )
        }

        val ctrl = ControlChannelServer(
            tabletId = tabletId,
            onSyncReceived = { sync -> applyRemoteSync(sync) },
            onRttMeasured = { rtt -> metrics.onRttUpdated(rtt) },
            whoisInfoProvider = {
                val model = com.lumadesk.security.LumaAuth.sanitizeField(Build.MODEL, "Android", 36)
                val screen = readScreenSize(ctx)
                val hevcFlag = if (_state.value.hevcSupported) "1" else "0"
                val reqPc = getActiveConnectRequestPcId()
                "LUMADESK_WHOIS_OK|$model|${LumaFrameProtocol.DEFAULT_MEDIA_PORT}|$screen|$hevcFlag|$tabletId|$reqPc"
            },
            onPcSeen = { pcId, pcName, ip -> recordPcSeen(pcId, pcName, ip) },
            verifyAuth = { clientId, pcName, nonce, proof, ip -> handleVerifyAuth(clientId, pcName, nonce, proof, ip) },
            verifyPair = { clientId, pcName, sNonce, cNonce, proof, rem, ip ->
                handleVerifyPair(clientId, pcName, sNonce, cNonce, proof, rem, ip)
            },
            onSessionClosed = { tok -> handleSessionClosed(tok) }
        )
        controlServer = ctrl
        controlJob = s.launch { ctrl.start() }

        val stream = LumaStreamServer(
            metrics = metrics,
            audioPlayer = audioPlayer,
            validateSessionToken = { tok, ip -> validateMediaToken(tok, ip) },
            onClientConnected = { host, transport ->
                reconnectGraceJob?.cancel()
                reconnectGraceJob = null
                udpReceiver?.resetReassembler()
                udpReceiver?.setAllowedRemoteIp(host)
                _state.update {
                    it.copy(
                        isConnected = true,
                        isReconnecting = false,
                        connectedHost = host,
                        pendingConnectPcId = "",
                        statusMessage = "Conectado via $transport ($host)"
                    )
                }
                // Informa preferências locais de áudio e teclado touch logo após conectar
                ctrl.sendAudioToggle(_state.value.audioEnabled)
                ctrl.sendAutoTouchKeyboard(_state.value.autoTouchKeyboard)
                LumaSessionService.updateNotification(ctx, "Conectado via $transport ($host)")
            },
            onClientDisconnected = { reason ->
                if (_state.value.isListening && _state.value.isConnected) {
                    // Preserva a tela por 5s durante oscilações breves (estilo Connection Loss Delay)
                    _state.update {
                        it.copy(isReconnecting = true, statusMessage = "Reconectando...")
                    }
                    reconnectGraceJob?.cancel()
                    reconnectGraceJob = s.launch {
                        delay(RECONNECT_GRACE_MS)
                        metrics.reset()
                        _state.update {
                            it.copy(
                                isConnected = false,
                                isReconnecting = false,
                                connectedHost = "",
                                statusMessage = if (it.isListening) "Aguardando Windows..." else reason
                            )
                        }
                        if (_state.value.isListening) {
                            LumaSessionService.updateNotification(ctx, "Aguardando Windows...")
                        }
                    }
                } else {
                    metrics.reset()
                    _state.update {
                        it.copy(
                            isConnected = false,
                            isReconnecting = false,
                            connectedHost = "",
                            statusMessage = if (it.isListening) "Aguardando Windows..." else reason
                        )
                    }
                }
            },
            onKeyframeNeeded = { ctrl.sendIdrRequest() },
            onBindError = { err ->
                _state.update { it.copy(statusMessage = err) }
            }
        ).also { it.setLatencyMode(_state.value.latencyMode) }
        streamServer = stream
        streamJob = s.launch { stream.start() }

        val udp = com.lumadesk.network.LumaUdpReceiver(
            onVideoFrame = { frame ->
                stream.submitExternalVideoFrame(
                    data = frame.data,
                    length = frame.data.size,
                    ptsUs = frame.ptsUs,
                    isKeyframe = frame.isKeyframe,
                    recoveredByFec = frame.recoveredByFec
                )
            },
            onBytesReceived = { bytes -> metrics.onVideoBytesReceived(bytes) },
            onFramesDropped = { delta -> metrics.onFrameDropped(delta) },
            onUdpVerified = { ctrl.sendUdpOk() }
        )
        udpReceiver = udp
        udpJob = s.launch { udp.start() }

        val disc = DiscoveryResponder(
            tabletId = tabletId,
            screenSizeProvider = { readScreenSize(ctx) },
            connectRequestedPcProvider = { getActiveConnectRequestPcId() },
            onPcSeen = { pcId, pcName, ip -> recordPcSeen(pcId, pcName, ip) },
            onBindError = { err ->
                _state.update { it.copy(statusMessage = err) }
            }
        )
        discoveryResponder = disc
        discoveryJob = s.launch { disc.start() }

        endpointPollJob = s.launch {
            while (isActive) {
                val updated = NetworkAddresses.listEndpoints()
                _state.update { cur ->
                    if (cur.endpoints != updated) cur.copy(endpoints = updated) else cur
                }
                publishDiscoveredPcs()
                delay(2_000)
            }
        }
    }

    fun stopListening() {
        reconnectGraceJob?.cancel()
        reconnectGraceJob = null
        controlServer?.sendReleaseAll()
        udpReceiver?.stop()
        udpReceiver = null
        streamServer?.stop()
        streamServer = null
        controlServer?.stop()
        controlServer = null
        discoveryResponder?.stop()
        discoveryResponder = null

        udpJob?.cancel()
        streamJob?.cancel()
        controlJob?.cancel()
        discoveryJob?.cancel()
        endpointPollJob?.cancel()
        scope?.cancel()
        scope = null

        releaseMulticastLock()
        releaseLowLatencyWifiLock()
        metrics.reset()
        _state.update {
            it.copy(
                isListening = false,
                isConnected = false,
                isReconnecting = false,
                connectedHost = "",
                statusMessage = "Pausado"
            )
        }
    }

    fun attachSurface(surface: Surface) {
        streamServer?.attachSurface(surface)
    }

    fun detachSurface() {
        controlServer?.sendReleaseAll()
        streamServer?.detachSurface()
    }

    fun setQualityIndex(index: Int) {
        val safe = index.coerceIn(0, QUALITY_PRESETS.lastIndex)
        prefs?.edit()?.putInt("quality_index", safe)?.apply()
        _state.update { it.copy(qualityIndex = safe) }
        pushConfigToWindows()
    }

    fun setTargetFps(fps: Int) {
        prefs?.edit()?.putInt("target_fps", fps)?.apply()
        _state.update { it.copy(targetFps = fps) }
        pushConfigToWindows()
    }

    fun setLatencyMode(mode: Int) {
        val safe = mode.coerceIn(0, 2)
        prefs?.edit()?.putInt("latency_mode", safe)?.apply()
        _state.update { it.copy(latencyMode = safe) }
        streamServer?.setLatencyMode(safe)
        pushConfigToWindows()
    }

    fun setCodec(codec: String) {
        val normalized = if (codec.equals("hevc", ignoreCase = true) && _state.value.hevcSupported) "hevc" else "h264"
        prefs?.edit()?.putString("codec", normalized)?.apply()
        _state.update { it.copy(codec = normalized) }
        pushConfigToWindows()
    }

    fun toggleAudio() = setAudioEnabled(!_state.value.audioEnabled)

    fun setAudioEnabled(enabled: Boolean) {
        prefs?.edit()?.putBoolean("audio_enabled", enabled)?.apply()
        audioPlayer.setEnabled(enabled)
        _state.update { it.copy(audioEnabled = enabled) }
        controlServer?.sendAudioToggle(enabled)
    }

    fun setFitScreen(fill: Boolean) {
        prefs?.edit()?.putBoolean("fit_screen", fill)?.apply()
        _state.update { it.copy(fitScreen = fill) }
    }

    fun setTouchMode(mode: TouchMode) {
        prefs?.edit()?.putInt("touch_mode", mode.ordinal)?.apply()
        controlServer?.sendReleaseAll()
        _state.update { it.copy(touchMode = mode) }
    }

    fun toggleShortcutBar() {
        val next = !_state.value.showShortcutBar
        prefs?.edit()?.putBoolean("show_shortcut_bar", next)?.apply()
        _state.update { it.copy(showShortcutBar = next) }
    }

    fun toggleAutoTouchKeyboard() {
        val next = !_state.value.autoTouchKeyboard
        prefs?.edit()?.putBoolean("auto_touch_keyboard", next)?.apply()
        _state.update { it.copy(autoTouchKeyboard = next) }
        controlServer?.sendAutoTouchKeyboard(next)
    }

    fun toggleWindowsKeyboard() {
        controlServer?.sendToggleWindowsKeyboard()
    }

    fun control(): ControlChannelServer? = controlServer

    private fun pushConfigToWindows() {
        val st = _state.value
        val preset = QUALITY_PRESETS.getOrElse(st.qualityIndex) { QUALITY_PRESETS[2] }
        controlServer?.sendConfig(st.targetFps, preset.bitrate, st.latencyMode, preset.scalePercent, st.codec)
    }

    private fun applyRemoteSync(sync: SyncSettings) {
        val matchedIdx = QUALITY_PRESETS.indexOfFirst {
            it.bitrate.equals(sync.bitrate, ignoreCase = true) && it.scalePercent == sync.scalePercent
        }.takeIf { it >= 0 } ?: _state.value.qualityIndex

        audioPlayer.setEnabled(sync.audioEnabled)
        streamServer?.setLatencyMode(sync.latencyMode)
        prefs?.edit()
            ?.putInt("quality_index", matchedIdx)
            ?.putInt("target_fps", sync.fps)
            ?.putInt("latency_mode", sync.latencyMode)
            ?.putString("codec", sync.codec)
            ?.putBoolean("audio_enabled", sync.audioEnabled)
            ?.putBoolean("auto_touch_keyboard", sync.autoTouchKeyboard)
            ?.apply()

        _state.update {
            it.copy(
                qualityIndex = matchedIdx,
                targetFps = sync.fps,
                latencyMode = sync.latencyMode.coerceIn(0, 2),
                codec = if (sync.codec == "hevc" && it.hevcSupported) "hevc" else "h264",
                audioEnabled = sync.audioEnabled,
                autoTouchKeyboard = sync.autoTouchKeyboard
            )
        }
    }

    private fun readScreenSize(ctx: Context): String {
        return try {
            val wm = ctx.getSystemService(Context.WINDOW_SERVICE) as WindowManager
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val b = wm.maximumWindowMetrics.bounds
                "${maxOf(b.width(), b.height())}x${minOf(b.width(), b.height())}"
            } else {
                @Suppress("DEPRECATION")
                val dm = DisplayMetrics().also { wm.defaultDisplay.getRealMetrics(it) }
                "${maxOf(dm.widthPixels, dm.heightPixels)}x${minOf(dm.widthPixels, dm.heightPixels)}"
            }
        } catch (_: Exception) {
            "1920x1080"
        }
    }

    private fun acquireLowLatencyWifiLock(ctx: Context) {
        try {
            val wifiManager = ctx.getSystemService(Context.WIFI_SERVICE) as WifiManager
            if (lowLatencyWifiLock?.isHeld == true) return
            val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                WifiManager.WIFI_MODE_FULL_LOW_LATENCY
            } else {
                @Suppress("DEPRECATION")
                WifiManager.WIFI_MODE_FULL_HIGH_PERF
            }
            lowLatencyWifiLock = wifiManager.createWifiLock(mode, "LumaDesk:LowLatency").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (_: Exception) {}
    }

    private fun releaseLowLatencyWifiLock() {
        try {
            if (lowLatencyWifiLock?.isHeld == true) lowLatencyWifiLock?.release()
        } catch (_: Exception) {}
        lowLatencyWifiLock = null
    }
    private fun acquireMulticastLock(ctx: Context) {
        try {
            val wifiManager = ctx.getSystemService(Context.WIFI_SERVICE) as WifiManager
            if (multicastLock?.isHeld == true) return
            multicastLock = wifiManager.createMulticastLock("LumaDesk:Discovery").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (_: Exception) {}
    }

    private fun releaseMulticastLock() {
        try {
            if (multicastLock?.isHeld == true) multicastLock?.release()
        } catch (_: Exception) {}
        multicastLock = null
    }
}

class LumaSessionService : Service() {
    companion object {
        const val CHANNEL_ID = "lumadesk_session"
        const val NOTIFICATION_ID = 4201
        const val ACTION_START = "com.lumadesk.START"
        const val ACTION_STOP = "com.lumadesk.STOP"

        @Volatile private var explicitStopRequested = false

        fun start(context: Context) {
            explicitStopRequested = false
            // Abre imediatamente as portas :9000/:9001/:9002 sem depender do timing do Service
            LumaSessionController.startListening(context)
            val intent = Intent(context, LumaSessionService::class.java).setAction(ACTION_START)
            try {
                context.startService(intent)
            } catch (_: Exception) {}
        }

        fun stop(context: Context) {
            explicitStopRequested = true
            LumaSessionController.stopListening()
            try {
                context.stopService(Intent(context, LumaSessionService::class.java))
            } catch (_: Exception) {}
        }

        fun updateNotification(context: Context, text: String) {
            try {
                val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                nm.notify(NOTIFICATION_ID, buildNotification(context, text))
            } catch (_: Exception) {}
        }

        private fun buildNotification(context: Context, text: String): Notification {
            ensureChannel(context)
            val openIntent = Intent(context, MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            }
            val openPending = PendingIntent.getActivity(
                context,
                0,
                openIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            val stopIntent = Intent(context, LumaSessionService::class.java).setAction(ACTION_STOP)
            val stopPending = PendingIntent.getService(
                context,
                1,
                stopIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            return Notification.Builder(context, CHANNEL_ID)
                .setSmallIcon(android.R.drawable.ic_menu_view)
                .setContentTitle("LumaDesk")
                .setContentText(text)
                .setOngoing(true)
                .setContentIntent(openPending)
                .addAction(Notification.Action.Builder(null, "Encerrar", stopPending).build())
                .build()
        }

        private fun ensureChannel(context: Context) {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
            val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            if (nm.getNotificationChannel(CHANNEL_ID) != null) return
            val ch = NotificationChannel(
                CHANNEL_ID,
                "Sessão LumaDesk",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Mantém a conexão de monitor estendido ativa em segundo plano"
            }
            nm.createNotificationChannel(ch)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            explicitStopRequested = true
            LumaSessionController.stopListening()
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return START_NOT_STICKY
        }

        try {
            val notification = buildNotification(this, "Aguardando Windows...")
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(
                    NOTIFICATION_ID,
                    notification,
                    android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK
                )
            } else {
                startForeground(NOTIFICATION_ID, notification)
            }
        } catch (_: Exception) {}

        LumaSessionController.startListening(this)
        return START_STICKY
    }

    override fun onDestroy() {
        if (explicitStopRequested) {
            LumaSessionController.stopListening()
        }
        super.onDestroy()
    }
}
