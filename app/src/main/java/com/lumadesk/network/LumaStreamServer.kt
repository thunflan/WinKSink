package com.lumadesk.network

import android.util.Log
import android.view.Surface
import com.lumadesk.media.LowLatencyAudioPlayer
import com.lumadesk.media.LowLatencyVideoDecoder
import com.lumadesk.protocol.LumaFrameProtocol
import com.lumadesk.stats.StreamMetrics
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket

/**
 * Servidor TCP :9000 do protocolo LumaFrame v1.
 *
 * - Cacheia StreamConfig, VIDEO_CONFIG (SPS/PPS/VPS) e último keyframe IDR para
 *   renderização imediata quando a SurfaceView monta (ou após alternar de app/rotacionar).
 * - Recria o MediaCodec de forma limpa ao receber novo STREAM_CONFIG no mesmo socket TCP.
 */
class LumaStreamServer(
    private val port: Int = LumaFrameProtocol.DEFAULT_MEDIA_PORT,
    private val metrics: StreamMetrics,
    private val audioPlayer: LowLatencyAudioPlayer,
    private val validateSessionToken: (token: String, peerIp: String) -> Boolean,
    private val onClientConnected: (host: String, transport: String) -> Unit,
    private val onClientDisconnected: (reason: String) -> Unit,
    private val onKeyframeNeeded: () -> Unit,
    private val onBindError: (String) -> Unit = {}
) {
    companion object {
        const val TAG = "LumaStreamServer"
        private const val SO_TIMEOUT_MS = 12_000
        private const val AUTH_TIMEOUT_MS = 5_000
    }

    @Volatile private var running = false
    @Volatile private var latencyMode: Int = 0

    private val decoderLock = Any()
    private var activeSurface: Surface? = null
    private var videoDecoder: LowLatencyVideoDecoder? = null
    private var currentConfig: LumaFrameProtocol.StreamConfig =
        LumaFrameProtocol.StreamConfig(codec = "h264", width = 1920, height = 1080, fps = 60)
    private var cachedVideoConfig: ByteArray? = null
    private var cachedKeyframe: ByteArray? = null
    private var cachedKeyframePtsUs: Long = 0L

    private var serverSocket: ServerSocket? = null
    private var clientSocket: Socket? = null

    fun setLatencyMode(mode: Int) {
        latencyMode = mode.coerceIn(0, 2)
        val bufBytes = receiveBufferForMode(latencyMode)
        try { clientSocket?.receiveBufferSize = bufBytes } catch (_: Exception) {}
        synchronized(decoderLock) {
            videoDecoder?.latencyMode = latencyMode
        }
    }

    fun attachSurface(surface: Surface) {
        synchronized(decoderLock) {
            activeSurface = surface
            rebuildDecoderLocked(replayCache = true)
        }
    }

    fun detachSurface() {
        synchronized(decoderLock) {
            activeSurface = null
            videoDecoder?.release()
            videoDecoder = null
        }
    }

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true

        try {
            var server: ServerSocket? = null
            var lastBindErr: Exception? = null
            for (attempt in 1..3) {
                try {
                    server = ServerSocket().apply {
                        reuseAddress = true
                        receiveBufferSize = receiveBufferForMode(latencyMode)
                        bind(InetSocketAddress(port))
                    }
                    break
                } catch (be: java.net.BindException) {
                    lastBindErr = be
                    if (attempt < 3) kotlinx.coroutines.delay(250)
                }
            }
            if (server == null) {
                val msg = "Porta TCP :$port ocupada (${lastBindErr?.message ?: "BindException"})"
                Log.e(TAG, msg)
                onBindError(msg)
                return@withContext
            }
            serverSocket = server
            Log.i(TAG, "LumaStreamServer ouvindo em TCP :$port")
            com.lumadesk.stats.DiagLog.log("TCP", "Ouvindo mídia em TCP :$port")

            while (running) {
                val sock = server.accept()
                sock.tcpNoDelay = true
                sock.soTimeout = AUTH_TIMEOUT_MS
                sock.receiveBufferSize = receiveBufferForMode(latencyMode)

                val host = sock.inetAddress?.hostAddress ?: ""
                val input = DataInputStream(BufferedInputStream(sock.getInputStream(), 64 * 1024))
                val authOk = try {
                    val authPkt = LumaFrameProtocol.readFrame(input, ByteArray(256))
                    if (authPkt != null && authPkt.type == LumaFrameProtocol.TYPE_AUTH && authPkt.length in 16..128) {
                        val token = String(authPkt.data, 0, authPkt.length, Charsets.UTF_8).trim()
                        validateSessionToken(token, host)
                    } else {
                        false
                    }
                } catch (_: Exception) {
                    false
                }

                if (!authOk) {
                    Log.w(TAG, "Conexão de mídia não autenticada rejeitada de $host")
                    com.lumadesk.stats.DiagLog.error("SEC", "Conexão de mídia rejeitada ($host)")
                    try { sock.close() } catch (_: Exception) {}
                    continue
                }

                sock.soTimeout = SO_TIMEOUT_MS
                clientSocket = sock

                val transport = NetworkAddresses.classifyPeerHost(host)
                metrics.onTransportChanged(transport)
                com.lumadesk.stats.DiagLog.onTcpConnected("$host ($transport)")
                Log.i(TAG, "Cliente Windows autenticado: $host ($transport)")
                onClientConnected(host, transport)

                readClientLoop(sock, input)

                try { sock.close() } catch (_: Exception) {}
                clientSocket = null
                synchronized(decoderLock) {
                    cachedVideoConfig = null
                    cachedKeyframe = null
                    videoDecoder?.release()
                    videoDecoder = null
                }
                if (running) {
                    com.lumadesk.stats.DiagLog.onTcpDisconnected("Conexão encerrada")
                    onClientDisconnected("Aguardando reconexão...")
                }
            }
        } catch (e: Exception) {
            if (running) {
                Log.e(TAG, "Erro no LumaStreamServer: ${e.message}", e)
                com.lumadesk.stats.DiagLog.error("TCP", ":$port ${e.message}")
                onBindError("Erro TCP :$port: ${e.message}")
                onClientDisconnected("Erro de rede: ${e.message}")
            }
        } finally {
            stop()
        }
    }

    private fun readClientLoop(sock: Socket, input: DataInputStream) {
        val reusable = ByteArray(256 * 1024)

        try {
            while (running && !sock.isClosed) {
                val pkt = LumaFrameProtocol.readFrame(input, reusable) ?: break
                when (pkt.type) {
                    LumaFrameProtocol.TYPE_STREAM_CONFIG -> {
                        val raw = String(pkt.data, 0, pkt.length, Charsets.UTF_8)
                        val cfg = LumaFrameProtocol.StreamConfig.parse(raw)
                        if (cfg != null) {
                            Log.i(TAG, "Novo StreamConfig: ${cfg.format()}")
                            com.lumadesk.stats.DiagLog.onStreamConfig("${cfg.width}x${cfg.height}@${cfg.fps} ${cfg.codec}")
                            metrics.onStreamInfo(cfg.width, cfg.height, cfg.codec)
                            audioPlayer.configure(cfg.audioRate, cfg.audioChannels)
                            synchronized(decoderLock) {
                                currentConfig = cfg
                                cachedVideoConfig = null
                                cachedKeyframe = null
                                rebuildDecoderLocked(replayCache = false)
                            }
                        }
                    }

                    LumaFrameProtocol.TYPE_VIDEO_CONFIG -> {
                        if (pkt.length > 0) {
                            val copy = pkt.data.copyOf(pkt.length)
                            metrics.onVideoBytesReceived(LumaFrameProtocol.HEADER_SIZE + pkt.length)
                            com.lumadesk.stats.DiagLog.onSpsPps(pkt.length)
                            synchronized(decoderLock) {
                                cachedVideoConfig = copy
                                videoDecoder?.submitCodecConfig(copy, copy.size, pkt.ptsUs)
                            }
                        }
                    }

                    LumaFrameProtocol.TYPE_VIDEO_FRAME -> {
                        if (pkt.length > 0) {
                            metrics.onVideoBytesReceived(LumaFrameProtocol.HEADER_SIZE + pkt.length)
                            metrics.onFrameReceived(recoveredByFec = false)
                            com.lumadesk.stats.DiagLog.onTcpVideoFrame(pkt.isKeyframe)
                            synchronized(decoderLock) {
                                if (pkt.isKeyframe) {
                                    cachedKeyframe = pkt.data.copyOf(pkt.length)
                                    cachedKeyframePtsUs = pkt.ptsUs
                                }
                                videoDecoder?.submitFrame(pkt.data, pkt.length, pkt.ptsUs, pkt.isKeyframe)
                            }
                        }
                    }

                    LumaFrameProtocol.TYPE_AUDIO_PCM -> {
                        audioPlayer.writePcm(pkt.data, 0, pkt.length)
                    }

                    LumaFrameProtocol.TYPE_HEARTBEAT -> {
                        // Mantém socket vivo dentro do SO_TIMEOUT_MS
                    }
                }
            }
        } catch (e: Exception) {
            Log.w(TAG, "Stream encerrado: ${e.message}")
            com.lumadesk.stats.DiagLog.log("TCP", "Stream encerrado: ${e.message}")
        }
    }

    /**
     * Recebe quadros reconstruídos via UDP + XOR FEC e alimenta
     * o mesmo MediaCodec e cache de keyframe sem head-of-line blocking do TCP.
     */
    fun submitExternalVideoFrame(
        data: ByteArray,
        length: Int,
        ptsUs: Long,
        isKeyframe: Boolean,
        recoveredByFec: Boolean
    ) {
        if (!running || length <= 0) return
        metrics.onFrameReceived(recoveredByFec = recoveredByFec)
        com.lumadesk.stats.DiagLog.onUdpFrame(isKeyframe)
        synchronized(decoderLock) {
            if (isKeyframe) {
                cachedKeyframe = data.copyOf(length)
                cachedKeyframePtsUs = ptsUs
            }
            videoDecoder?.submitFrame(data, length, ptsUs, isKeyframe)
        }
    }

    private fun rebuildDecoderLocked(replayCache: Boolean) {
        videoDecoder?.release()
        videoDecoder = null

        val surface = activeSurface ?: return
        if (!surface.isValid) return

        val mime = LowLatencyVideoDecoder.mimeForCodec(currentConfig.codec)
        val decoder = LowLatencyVideoDecoder(
            surface = surface,
            metrics = metrics,
            codecMime = mime,
            width = currentConfig.width,
            height = currentConfig.height,
            targetFps = currentConfig.fps,
            onKeyframeNeeded = onKeyframeNeeded
        ).also {
            it.latencyMode = latencyMode
        }

        if (decoder.start()) {
            videoDecoder = decoder
            if (replayCache) {
                val cfg = cachedVideoConfig
                val key = cachedKeyframe
                if (cfg != null) {
                    decoder.submitCodecConfig(cfg, cfg.size, 0L)
                }
                if (key != null) {
                    decoder.submitFrame(key, key.size, cachedKeyframePtsUs, isKeyframe = true)
                } else {
                    onKeyframeNeeded()
                }
            }
        }
    }

    private fun receiveBufferForMode(mode: Int): Int = when (mode) {
        0 -> 256 * 1024
        1 -> 384 * 1024
        else -> 512 * 1024
    }

    fun stop() {
        running = false
        try { clientSocket?.close() } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        clientSocket = null
        serverSocket = null
        synchronized(decoderLock) {
            videoDecoder?.release()
            videoDecoder = null
            cachedVideoConfig = null
            cachedKeyframe = null
        }
    }
}
