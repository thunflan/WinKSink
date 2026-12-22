package com.wink.sink

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.view.KeyEvent
import android.view.Surface
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.lifecycleScope
import com.wink.sink.input.AndroidKeyToVk
import com.wink.sink.media.LowLatencyVideoDecoder
import com.wink.sink.network.ControlChannelServer
import com.wink.sink.network.DirectStreamServer
import com.wink.sink.stats.StreamMetrics
import com.wink.sink.ui.HomeScreen
import com.wink.sink.ui.MirrorScreen
import com.wink.sink.ui.QUALITY_PRESETS
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private val metrics = StreamMetrics()
    private var streamServer: DirectStreamServer? = null
    private var controlServer: ControlChannelServer? = null
    private var serverJob: Job? = null
    private var controlJob: Job? = null
    private var videoDecoder: LowLatencyVideoDecoder? = null
    private var lowLatencyWifiLock: WifiManager.WifiLock? = null

    private var tabletIp by mutableStateOf("...")
    private var isListening by mutableStateOf(false)
    private var isConnected by mutableStateOf(false)
    private var statusMessage by mutableStateOf("Pronto para ativar")

    // Preferências ao vivo (estilo spacedesk)
    private var controlEnabled by mutableStateOf(true)
    private var qualityIndex by mutableIntStateOf(1) // Média (10M / 85%)
    private var targetFps by mutableIntStateOf(60)
    private var latencyMode by mutableIntStateOf(0) // 0 = Zero Latência (Direto)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableImmersiveMode()
        tabletIp = DirectStreamServer.getLocalIpv4()

        startListening()

        setContent {
            val stats by metrics.stats.collectAsState()

            if (isConnected) {
                MirrorScreen(
                    stats = stats,
                    controlEnabled = controlEnabled,
                    qualityIndex = qualityIndex,
                    fps = targetFps,
                    latencyMode = latencyMode,
                    onToggleControl = { controlEnabled = !controlEnabled },
                    onQualityChange = { idx ->
                        qualityIndex = idx
                        pushConfigToWindows()
                    },
                    onFpsChange = { newFps ->
                        targetFps = newFps
                        pushConfigToWindows()
                    },
                    onLatencyChange = { mode ->
                        latencyMode = mode
                        streamServer?.setLatencyMode(mode)
                        videoDecoder?.latencyMode = mode
                        pushConfigToWindows()
                    },
                    onMouseMove = { nx, ny -> controlServer?.sendMouseMove(nx, ny) },
                    onMouseDown = { btn -> controlServer?.sendMouseDown(btn) },
                    onMouseUp = { btn -> controlServer?.sendMouseUp(btn) },
                    onMouseWheel = { delta -> controlServer?.sendMouseWheel(delta) },
                    onSurfaceReady = { surface -> startDecoder(surface) },
                    onSurfaceDestroyed = { stopDecoder() },
                    onDisconnect = { stopListening() }
                )
            } else {
                HomeScreen(
                    tabletIp = tabletIp,
                    port = DirectStreamServer.DEFAULT_PORT,
                    isListening = isListening,
                    statusMessage = statusMessage,
                    onStartListening = { startListening() },
                    onStopListening = { stopListening() }
                )
            }
        }
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if (isConnected && controlEnabled) {
            val vk = AndroidKeyToVk.toVkCode(event.keyCode)
            if (vk > 0) {
                when (event.action) {
                    KeyEvent.ACTION_DOWN -> {
                        controlServer?.sendKeyDown(vk)
                        return true
                    }
                    KeyEvent.ACTION_UP -> {
                        controlServer?.sendKeyUp(vk)
                        return true
                    }
                }
            }
        }
        return super.dispatchKeyEvent(event)
    }

    private fun pushConfigToWindows() {
        val preset = QUALITY_PRESETS.getOrElse(qualityIndex) { QUALITY_PRESETS[1] }
        controlServer?.sendConfig(targetFps, preset.bitrate, latencyMode, preset.scalePercent)
    }

    private fun startListening() {
        if (isListening) return
        tabletIp = DirectStreamServer.getLocalIpv4()
        acquireLowLatencyWifiLock()

        val ctrl = ControlChannelServer()
        controlServer = ctrl
        controlJob = lifecycleScope.launch { ctrl.start() }

        val server = DirectStreamServer(
            port = DirectStreamServer.DEFAULT_PORT,
            onClientConnected = { host ->
                runOnUiThread {
                    isConnected = true
                    statusMessage = "Conectado a $host"
                }
            },
            onClientDisconnected = { reason ->
                runOnUiThread {
                    stopDecoder()
                    isConnected = false
                    statusMessage = if (isListening) "Aguardando Windows..." else reason
                }
            }
        ).also { it.setLatencyMode(latencyMode) }
        streamServer = server
        isListening = true
        statusMessage = "Aguardando Windows em $tabletIp:${DirectStreamServer.DEFAULT_PORT}"
        serverJob = lifecycleScope.launch { server.start() }
    }

    private fun startDecoder(surface: Surface) {
        stopDecoder()
        val decoder = LowLatencyVideoDecoder(surface = surface, metrics = metrics).also {
            it.latencyMode = latencyMode
        }
        decoder.start()
        videoDecoder = decoder

        streamServer?.setListeners(
            onFrame = { data, length, ptsUs ->
                decoder.decodeFrame(data, 0, length, ptsUs)
            },
            onBytes = { bytes ->
                metrics.onVideoBytesReceived(bytes)
            }
        )
    }

    private fun stopDecoder() {
        streamServer?.setListeners(onFrame = null, onBytes = null)
        videoDecoder?.release()
        videoDecoder = null
        metrics.reset()
    }

    private fun stopListening() {
        isListening = false
        isConnected = false
        stopDecoder()
        streamServer?.stop()
        streamServer = null
        serverJob?.cancel()
        serverJob = null
        controlServer?.stop()
        controlServer = null
        controlJob?.cancel()
        controlJob = null
        releaseLowLatencyWifiLock()
        statusMessage = "Parado"
    }

    private fun acquireLowLatencyWifiLock() {
        val wifiManager = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
        if (lowLatencyWifiLock?.isHeld == true) return
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        } else {
            @Suppress("DEPRECATION")
            WifiManager.WIFI_MODE_FULL_HIGH_PERF
        }
        lowLatencyWifiLock = wifiManager.createWifiLock(mode, "WinKSink:LowLatency").apply {
            setReferenceCounted(false)
            acquire()
        }
    }

    private fun releaseLowLatencyWifiLock() {
        try {
            if (lowLatencyWifiLock?.isHeld == true) {
                lowLatencyWifiLock?.release()
            }
        } catch (_: Exception) {}
        lowLatencyWifiLock = null
    }

    private fun enableImmersiveMode() {
        WindowCompat.setDecorFitsSystemWindows(window, false)
        WindowInsetsControllerCompat(window, window.decorView).apply {
            hide(WindowInsetsCompat.Type.systemBars())
            systemBarsBehavior =
                WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    override fun onDestroy() {
        stopListening()
        super.onDestroy()
    }
}
