package com.wink.sink

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Bundle
import android.view.Surface
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.lifecycleScope
import com.wink.sink.media.LowLatencyVideoDecoder
import com.wink.sink.network.DirectStreamServer
import com.wink.sink.stats.StreamMetrics
import com.wink.sink.ui.HomeScreen
import com.wink.sink.ui.MirrorScreen
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private val metrics = StreamMetrics()
    private var streamServer: DirectStreamServer? = null
    private var serverJob: Job? = null
    private var videoDecoder: LowLatencyVideoDecoder? = null
    private var lowLatencyWifiLock: WifiManager.WifiLock? = null

    private var tabletIp by mutableStateOf("...")
    private var isListening by mutableStateOf(false)
    private var isConnected by mutableStateOf(false)
    private var statusMessage by mutableStateOf("Pronto para ativar")

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableImmersiveMode()
        tabletIp = DirectStreamServer.getLocalIpv4()

        // Inicia automaticamente ao abrir o app para experiência de 0 cliques
        startListening()

        setContent {
            val stats by metrics.stats.collectAsState()

            if (isConnected) {
                MirrorScreen(
                    stats = stats,
                    audioEnabled = false,
                    onToggleAudio = { },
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

    private fun startListening() {
        if (isListening) return
        tabletIp = DirectStreamServer.getLocalIpv4()
        acquireLowLatencyWifiLock()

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
        )
        streamServer = server
        isListening = true
        statusMessage = "Aguardando Windows em $tabletIp:${DirectStreamServer.DEFAULT_PORT}"
        serverJob = lifecycleScope.launch { server.start() }
    }

    private fun startDecoder(surface: Surface) {
        stopDecoder()
        val decoder = LowLatencyVideoDecoder(surface = surface, metrics = metrics)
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
