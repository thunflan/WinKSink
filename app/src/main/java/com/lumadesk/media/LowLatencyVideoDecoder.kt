package com.lumadesk.media

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.util.Log
import android.view.Surface
import com.lumadesk.stats.StreamMetrics
import java.nio.ByteBuffer

/**
 * Decodificador de vídeo de hardware (H.264 ou HEVC) com renderização zero-copy em SurfaceView.
 *
 * Blindagem de estabilidade:
 * - Drena buffers de saída antes E depois de submeter entrada (evita travar a fila do codec).
 * - Timeouts dedicados para CODEC_CONFIG (15 ms), keyframe (12 ms) e P-frame (4 ms).
 * - Se um P-frame for descartado, aguarda o próximo keyframe e dispara onKeyframeNeeded()
 *   para evitar artefatos/borrões na imagem.
 */
class LowLatencyVideoDecoder(
    private val surface: Surface,
    private val metrics: StreamMetrics,
    private val codecMime: String = MediaFormat.MIMETYPE_VIDEO_AVC,
    private val width: Int = 1920,
    private val height: Int = 1080,
    private val onKeyframeNeeded: (() -> Unit)? = null
) {
    companion object {
        private const val TAG = "LumaVideoDecoder"
        private const val CONFIG_TIMEOUT_US = 15_000L
        private const val KEYFRAME_TIMEOUT_US = 12_000L
        private const val FRAME_TIMEOUT_US = 4_000L

        fun mimeForCodec(codec: String): String =
            if (codec.equals("hevc", ignoreCase = true) || codec.equals("h265", ignoreCase = true)) {
                MediaFormat.MIMETYPE_VIDEO_HEVC
            } else {
                MediaFormat.MIMETYPE_VIDEO_AVC
            }

        fun isHardwareHevcSupported(): Boolean {
            return try {
                val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
                list.codecInfos.any { info ->
                    !info.isEncoder &&
                        info.supportedTypes.any { it.equals(MediaFormat.MIMETYPE_VIDEO_HEVC, ignoreCase = true) } &&
                        isHardwareAccelerated(info)
                }
            } catch (_: Exception) {
                false
            }
        }

        private fun isHardwareAccelerated(info: MediaCodecInfo): Boolean {
            return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                info.isHardwareAccelerated && !info.isSoftwareOnly
            } else {
                val n = info.name.lowercase()
                !n.startsWith("omx.google.") && !n.startsWith("c2.android.")
            }
        }
    }

    private var codec: MediaCodec? = null
    private val bufferInfo = MediaCodec.BufferInfo()
    private val lock = Any()
    @Volatile private var started = false
    @Volatile var latencyMode: Int = 0 // 0=Zero, 1=Equilibrado, 2=Estável
    @Volatile private var waitingForKeyframe = false
    @Volatile private var lastIdrRequestMs = 0L

    fun start(): Boolean = synchronized(lock) {
        if (started) return true
        return try {
            val safeW = width.coerceAtLeast(16)
            val safeH = height.coerceAtLeast(16)
            val format = MediaFormat.createVideoFormat(codecMime, safeW, safeH).apply {
                setInteger(MediaFormat.KEY_PRIORITY, 0) // tempo real
                setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                }
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, (safeW * safeH).coerceAtLeast(1024 * 1024))
            }

            val decoder = MediaCodec.createDecoderByType(codecMime)
            decoder.configure(format, surface, null, 0)
            decoder.start()
            codec = decoder
            started = true
            waitingForKeyframe = true
            Log.i(TAG, "Decoder iniciado ($codecMime ${safeW}x$safeH, ultra-low-latency)")
            true
        } catch (e: Exception) {
            Log.e(TAG, "Falha ao iniciar decoder ($codecMime): ${e.message}", e)
            codec = null
            started = false
            false
        }
    }

    fun submitCodecConfig(data: ByteArray, length: Int, ptsUs: Long): Unit = synchronized(lock) {
        val decoder = codec ?: return@synchronized
        if (!started || length <= 0) return@synchronized
        try {
            drainOutputs(decoder, System.nanoTime())
            val inIndex = decoder.dequeueInputBuffer(CONFIG_TIMEOUT_US)
            if (inIndex >= 0) {
                val inputBuffer = decoder.getInputBuffer(inIndex) ?: return@synchronized
                ensureCapacityAndPut(inputBuffer, data, length)
                decoder.queueInputBuffer(inIndex, 0, length, ptsUs, MediaCodec.BUFFER_FLAG_CODEC_CONFIG)
            }
        } catch (e: Exception) {
            Log.w(TAG, "Erro ao enviar CODEC_CONFIG: ${e.message}")
        }
    }

    fun submitFrame(data: ByteArray, length: Int, ptsUs: Long, isKeyframe: Boolean): Unit = synchronized(lock) {
        val decoder = codec ?: return@synchronized
        if (!started || length <= 0) return@synchronized

        if (waitingForKeyframe && !isKeyframe) {
            maybeRequestKeyframe()
            return@synchronized
        }

        val submitNs = System.nanoTime()
        val timeoutUs = if (isKeyframe) {
            KEYFRAME_TIMEOUT_US
        } else if (latencyMode == 0) {
            FRAME_TIMEOUT_US
        } else {
            6_000L
        }

        try {
            drainOutputs(decoder, submitNs)

            var inIndex = decoder.dequeueInputBuffer(timeoutUs)
            if (inIndex < 0 && isKeyframe) {
                drainOutputs(decoder, submitNs)
                inIndex = decoder.dequeueInputBuffer(KEYFRAME_TIMEOUT_US)
            }

            if (inIndex >= 0) {
                val inputBuffer = decoder.getInputBuffer(inIndex)
                if (inputBuffer != null) {
                    if (length > inputBuffer.capacity()) {
                        Log.w(TAG, "Frame maior que buffer de entrada ($length > ${inputBuffer.capacity()}); descartando.")
                        waitingForKeyframe = true
                        maybeRequestKeyframe()
                        return@synchronized
                    }
                    inputBuffer.clear()
                    inputBuffer.put(data, 0, length)
                    val flags = if (isKeyframe) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
                    decoder.queueInputBuffer(inIndex, 0, length, ptsUs, flags)
                    if (isKeyframe) waitingForKeyframe = false
                }
            } else {
                waitingForKeyframe = true
                maybeRequestKeyframe()
            }

            drainOutputs(decoder, submitNs)
        } catch (e: Exception) {
            Log.w(TAG, "Erro ao decodificar frame: ${e.message}")
            waitingForKeyframe = true
            maybeRequestKeyframe()
        }
    }

    private fun ensureCapacityAndPut(buf: ByteBuffer, data: ByteArray, length: Int) {
        buf.clear()
        val safeLen = length.coerceAtMost(buf.capacity())
        buf.put(data, 0, safeLen)
    }

    private fun drainOutputs(decoder: MediaCodec, submitNs: Long) {
        var latestOutIndex = -1
        while (true) {
            val outIndex = decoder.dequeueOutputBuffer(bufferInfo, 0L)
            when {
                outIndex >= 0 -> {
                    if (latencyMode <= 1) {
                        if (latestOutIndex >= 0) {
                            decoder.releaseOutputBuffer(latestOutIndex, false)
                        }
                        latestOutIndex = outIndex
                    } else {
                        decoder.releaseOutputBuffer(outIndex, true)
                        metrics.onFrameDecoded(System.nanoTime() - submitNs)
                    }
                }
                outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                    val outFormat = decoder.outputFormat
                    val w = if (outFormat.containsKey(MediaFormat.KEY_WIDTH)) outFormat.getInteger(MediaFormat.KEY_WIDTH) else width
                    val h = if (outFormat.containsKey(MediaFormat.KEY_HEIGHT)) outFormat.getInteger(MediaFormat.KEY_HEIGHT) else height
                    metrics.onResolutionChanged(w, h)
                    Log.i(TAG, "Resolução ativa do stream: ${w}x$h")
                }
                else -> break
            }
        }

        if (latestOutIndex >= 0) {
            decoder.releaseOutputBuffer(latestOutIndex, true)
            metrics.onFrameDecoded(System.nanoTime() - submitNs)
        }
    }

    private fun maybeRequestKeyframe() {
        val now = System.currentTimeMillis()
        if (now - lastIdrRequestMs >= 450L) {
            lastIdrRequestMs = now
            onKeyframeNeeded?.invoke()
        }
    }

    fun release() = synchronized(lock) {
        started = false
        try {
            codec?.stop()
        } catch (_: Exception) {}
        try {
            codec?.release()
        } catch (_: Exception) {}
        codec = null
    }
}
