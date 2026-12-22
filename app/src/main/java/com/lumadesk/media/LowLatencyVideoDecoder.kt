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
import java.util.concurrent.ConcurrentHashMap

/**
 * Decodificador de vídeo de hardware (H.264 ou HEVC) com renderização zero-copy em SurfaceView
 * e thread dedicada de saída para máxima fluidez (60/120 FPS lisos):
 *
 * - Thread de entrada (TCP) apenas enfileira buffers de entrada sem bloquear aguardando saída.
 * - Thread dedicada de saída (LumaVideoOutput) acorda imediatamente quando o hardware termina
 *   cada quadro e o renderiza na SurfaceView sem esperar o próximo pacote de rede.
 * - Nunca descarta quadros por jitter leve; só pula se houver acúmulo real (> 2 quadros na fila).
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
        private const val CONFIG_TIMEOUT_US = 25_000L
        private const val KEYFRAME_TIMEOUT_US = 25_000L
        private const val FRAME_TIMEOUT_US = 15_000L
        private const val OUTPUT_POLL_TIMEOUT_US = 10_000L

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

    private val stateLock = Any()
    private val inputLock = Any()
    @Volatile private var codec: MediaCodec? = null
    @Volatile private var started = false
    @Volatile var latencyMode: Int = 0 // 0=Zero, 1=Equilibrado, 2=Estável
    @Volatile private var waitingForKeyframe = true
    @Volatile private var lastIdrRequestMs = 0L

    private var outputThread: Thread? = null
    private val submitTimesNs = ConcurrentHashMap<Long, Long>()

    fun start(): Boolean = synchronized(stateLock) {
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
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, (safeW * safeH).coerceAtLeast(2 * 1024 * 1024))
            }

            val decoder = MediaCodec.createDecoderByType(codecMime)
            decoder.configure(format, surface, null, 0)
            decoder.start()
            codec = decoder
            started = true
            waitingForKeyframe = true
            submitTimesNs.clear()

            outputThread = Thread({ runOutputLoop(decoder) }, "LumaVideoOutput").apply {
                priority = Thread.MAX_PRIORITY
                isDaemon = true
                start()
            }

            Log.i(TAG, "Decoder iniciado ($codecMime ${safeW}x$safeH, thread dedicada de saída)")
            true
        } catch (e: Exception) {
            Log.e(TAG, "Falha ao iniciar decoder ($codecMime): ${e.message}", e)
            codec = null
            started = false
            false
        }
    }

    fun submitCodecConfig(data: ByteArray, length: Int, ptsUs: Long): Unit = synchronized(inputLock) {
        val decoder = codec ?: return@synchronized
        if (!started || length <= 0) return@synchronized
        try {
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

    fun submitFrame(data: ByteArray, length: Int, ptsUs: Long, isKeyframe: Boolean): Unit = synchronized(inputLock) {
        val decoder = codec ?: return@synchronized
        if (!started || length <= 0) return@synchronized

        if (waitingForKeyframe && !isKeyframe) {
            maybeRequestKeyframe()
            return@synchronized
        }

        val timeoutUs = if (isKeyframe) KEYFRAME_TIMEOUT_US else FRAME_TIMEOUT_US
        try {
            val inIndex = decoder.dequeueInputBuffer(timeoutUs)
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
                    if (submitTimesNs.size > 64) submitTimesNs.clear()
                    submitTimesNs[ptsUs] = System.nanoTime()
                    val flags = if (isKeyframe) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
                    decoder.queueInputBuffer(inIndex, 0, length, ptsUs, flags)
                    if (isKeyframe) waitingForKeyframe = false
                }
            } else {
                waitingForKeyframe = true
                maybeRequestKeyframe()
            }
        } catch (e: Exception) {
            if (started) {
                Log.w(TAG, "Erro ao decodificar frame: ${e.message}")
                waitingForKeyframe = true
                maybeRequestKeyframe()
            }
        }
    }

    private fun runOutputLoop(decoder: MediaCodec) {
        val info = MediaCodec.BufferInfo()
        val readyIndices = IntArray(8)
        val readyPts = LongArray(8)

        while (started && codec === decoder) {
            try {
                val firstIdx = decoder.dequeueOutputBuffer(info, OUTPUT_POLL_TIMEOUT_US)
                when {
                    firstIdx >= 0 -> {
                        var count = 0
                        readyIndices[count] = firstIdx
                        readyPts[count] = info.presentationTimeUs
                        count++

                        // Drena quaisquer outros frames já decodificados imediatamente (sem esperar)
                        while (count < readyIndices.size) {
                            val nextIdx = decoder.dequeueOutputBuffer(info, 0L)
                            if (nextIdx >= 0) {
                                readyIndices[count] = nextIdx
                                readyPts[count] = info.presentationTimeUs
                                count++
                            } else {
                                if (nextIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                                    handleFormatChanged(decoder)
                                }
                                break
                            }
                        }

                        // No modo Zero, se acumulou > 2 frames de atraso, pula os antigos e renderiza o mais novo
                        if (latencyMode == 0 && count > 2) {
                            for (i in 0 until count - 1) {
                                decoder.releaseOutputBuffer(readyIndices[i], false)
                                submitTimesNs.remove(readyPts[i])
                            }
                            renderOutput(decoder, readyIndices[count - 1], readyPts[count - 1])
                        } else {
                            // Renderiza todos em ordem para máxima fluidez sem engasgos
                            for (i in 0 until count) {
                                renderOutput(decoder, readyIndices[i], readyPts[i])
                            }
                        }
                    }

                    firstIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                        handleFormatChanged(decoder)
                    }
                }
            } catch (_: IllegalStateException) {
                break
            } catch (e: Exception) {
                if (started) Log.w(TAG, "Erro na thread de saída: ${e.message}")
            }
        }
    }

    private fun renderOutput(decoder: MediaCodec, index: Int, ptsUs: Long) {
        decoder.releaseOutputBuffer(index, true)
        val startNs = submitTimesNs.remove(ptsUs)
        val decodeNs = if (startNs != null) (System.nanoTime() - startNs).coerceAtLeast(0L) else 0L
        metrics.onFrameDecoded(decodeNs)
    }

    private fun handleFormatChanged(decoder: MediaCodec) {
        try {
            val outFormat = decoder.outputFormat
            val w = if (outFormat.containsKey(MediaFormat.KEY_WIDTH)) outFormat.getInteger(MediaFormat.KEY_WIDTH) else width
            val h = if (outFormat.containsKey(MediaFormat.KEY_HEIGHT)) outFormat.getInteger(MediaFormat.KEY_HEIGHT) else height
            metrics.onResolutionChanged(w, h)
            Log.i(TAG, "Resolução ativa do stream: ${w}x$h")
        } catch (_: Exception) {}
    }

    private fun ensureCapacityAndPut(buf: ByteBuffer, data: ByteArray, length: Int) {
        buf.clear()
        val safeLen = length.coerceAtMost(buf.capacity())
        buf.put(data, 0, safeLen)
    }

    private fun maybeRequestKeyframe() {
        val now = System.currentTimeMillis()
        if (now - lastIdrRequestMs >= 1500L) {
            lastIdrRequestMs = now
            onKeyframeNeeded?.invoke()
        }
    }

    fun release() = synchronized(stateLock) {
        started = false
        val t = outputThread
        outputThread = null
        val d = codec
        codec = null
        synchronized(inputLock) {
            try { d?.stop() } catch (_: Exception) {}
            try { d?.release() } catch (_: Exception) {}
        }
        try { t?.join(250) } catch (_: Exception) {}
        submitTimesNs.clear()
    }
}
