package com.wink.sink

import android.content.pm.PackageManager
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
import com.wink.sink.media.MpegTsDemuxer
import com.wink.sink.media.OptionalAudioPlayer
import com.wink.sink.media.UdpTsReceiver
import com.wink.sink.rtsp.RtspWfdServer
import com.wink.sink.shizuku.P2pSessionManager
import com.wink.sink.shizuku.ReceiverState
import com.wink.sink.shizuku.WfdShizukuService
import com.wink.sink.stats.StreamMetrics
import com.wink.sink.ui.HomeScreen
import com.wink.sink.ui.MirrorScreen
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import rikka.shizuku.Shizuku

class MainActivity : ComponentActivity() {

    private val shizukuService = WfdShizukuService()
    private val metrics = StreamMetrics()
    private val audioPlayer = OptionalAudioPlayer()
    private lateinit var sessionManager: P2pSessionManager

    private var rtspServer: RtspWfdServer? = null
    private var rtspJob: Job? = null
    private var videoDecoder: LowLatencyVideoDecoder? = null
    private var udpReceiver: UdpTsReceiver? = null

    private var shizukuReady by mutableStateOf(false)
    private var shizukuGranted by mutableStateOf(false)
    private var audioEnabled by mutableStateOf(false)

    private val permissionListener =
        Shizuku.OnRequestPermissionResultListener { requestCode, grantResult ->
            if (requestCode == WfdShizukuService.REQUEST_CODE_SHIZUKU) {
                shizukuGranted = grantResult == PackageManager.PERMISSION_GRANTED
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableImmersiveMode()

        sessionManager = P2pSessionManager(this, shizukuService)
        Shizuku.addRequestPermissionResultListener(permissionListener)
        refreshShizukuStatus()

        setContent {
            val receiverState by sessionManager.state.collectAsState()
            val stats by metrics.stats.collectAsState()

            if (receiverState is ReceiverState.Connected) {
                MirrorScreen(
                    stats = stats,
                    audioEnabled = audioEnabled,
                    onToggleAudio = { toggleAudio(!audioEnabled) },
                    onSurfaceReady = { surface -> startMediaPipeline(surface) },
                    onSurfaceDestroyed = { stopMediaPipeline() },
                    onDisconnect = { stopReceiver() }
                )
            } else {
                HomeScreen(
                    receiverState = receiverState,
                    shizukuReady = shizukuReady,
                    shizukuPermissionGranted = shizukuGranted,
                    audioEnabled = audioEnabled,
                    onToggleAudio = { toggleAudio(it) },
                    onRequestShizuku = {
                        shizukuService.requestPermission()
                        refreshShizukuStatus()
                    },
                    onActivateReceiver = { startReceiver() },
                    onStopReceiver = { stopReceiver() }
                )
            }
        }
    }

    private fun refreshShizukuStatus() {
        shizukuReady = shizukuService.isShizukuAvailable()
        shizukuGranted = shizukuService.hasPermission()
    }

    private fun toggleAudio(enable: Boolean) {
        audioEnabled = enable
        audioPlayer.setEnabled(enable)
    }

    private fun startReceiver() {
        ensureWifiDirectPermissions()
        sessionManager.startAdvertising()
        val server = RtspWfdServer(
            audioEnabledProvider = { audioEnabled },
            onSourceConnected = { host ->
                runOnUiThread { sessionManager.markConnected(host) }
            },
            onPlayStarted = {
                // MediaPipeline inicia assim que o SurfaceView estiver pronto
            },
            onSessionClosed = {
                runOnUiThread { stopReceiver() }
            }
        )
        rtspServer = server
        rtspJob = lifecycleScope.launch { server.start() }
    }

    private fun ensureWifiDirectPermissions() {
        val perms = if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.TIRAMISU) {
            arrayOf(android.Manifest.permission.NEARBY_WIFI_DEVICES)
        } else {
            arrayOf(android.Manifest.permission.ACCESS_FINE_LOCATION)
        }
        val missing = perms.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (missing.isNotEmpty()) {
            requestPermissions(missing.toTypedArray(), 2001)
        }
    }

    private fun startMediaPipeline(surface: Surface) {
        stopMediaPipeline()
        val decoder = LowLatencyVideoDecoder(surface = surface, metrics = metrics)
        decoder.start()
        videoDecoder = decoder

        val demuxer = MpegTsDemuxer(
            onVideoAccessUnit = { data, length, ptsUs ->
                decoder.decodeFrame(data, 0, length, ptsUs)
            },
            onAudioPayload = { data, offset, length ->
                audioPlayer.writePcm(data, offset, length)
            }
        )

        udpReceiver = UdpTsReceiver(
            port = RtspWfdServer.DEFAULT_RTP_PORT,
            demuxer = demuxer,
            metrics = metrics,
            onSeverePacketLoss = { rtspServer?.requestIdrFrame() }
        ).also { it.start() }
    }

    private fun stopMediaPipeline() {
        udpReceiver?.stop()
        udpReceiver = null
        videoDecoder?.release()
        videoDecoder = null
        metrics.reset()
    }

    private fun stopReceiver() {
        stopMediaPipeline()
        rtspServer?.stop()
        rtspServer = null
        rtspJob?.cancel()
        rtspJob = null
        sessionManager.stopAdvertising()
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
        stopReceiver()
        audioPlayer.release()
        Shizuku.removeRequestPermissionResultListener(permissionListener)
        super.onDestroy()
    }
}
