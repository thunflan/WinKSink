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

data class LumaSessionState(
    val isListening: Boolean = false,
    val isConnected: Boolean = false,
    val isReconnecting: Boolean = false,
    val connectedHost: String = "",
    val statusMessage: String = "Pronto para conectar",
    val endpoints: List<NetworkEndpoint> = emptyList(),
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

    fun init(context: Context) {
        if (appContext != null) return
        val ctx = context.applicationContext
        appContext = ctx
        val p = ctx.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        prefs = p

        val hevcOk = LowLatencyVideoDecoder.isHardwareHevcSupported()
        val savedAudio = p.getBoolean("audio_enabled", false)
        val savedTouchOrdinal = p.getInt("touch_mode", TouchMode.WINDOWS_TOUCH.ordinal)
            .coerceIn(0, TouchMode.entries.lastIndex)

        audioPlayer.setEnabled(savedAudio)
        _state.value = LumaSessionState(
            endpoints = NetworkAddresses.listEndpoints(),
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
            onSyncReceived = { sync -> applyRemoteSync(sync) },
            onRttMeasured = { rtt -> metrics.onRttUpdated(rtt) },
            whoisInfoProvider = {
                val model = (Build.MODEL ?: "Android").replace('|', ' ')
                val screen = readScreenSize(ctx)
                val hevcFlag = if (_state.value.hevcSupported) "1" else "0"
                "LUMADESK_WHOIS_OK|$model|${LumaFrameProtocol.DEFAULT_MEDIA_PORT}|$screen|$hevcFlag"
            }
        )
        controlServer = ctrl
        controlJob = s.launch { ctrl.start() }

        val stream = LumaStreamServer(
            metrics = metrics,
            audioPlayer = audioPlayer,
            onClientConnected = { host, transport ->
                reconnectGraceJob?.cancel()
                reconnectGraceJob = null
                udpReceiver?.resetReassembler()
                _state.update {
                    it.copy(
                        isConnected = true,
                        isReconnecting = false,
                        connectedHost = host,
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
            screenSizeProvider = { readScreenSize(ctx) },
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
