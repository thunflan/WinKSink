package com.wink.sink.media

import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.util.Log
import android.view.Surface
import com.wink.sink.stats.StreamMetrics

/**
 * Decodificador H.264 de hardware com renderização zero-copy em SurfaceView.
 * Ultra-baixa latência: KEY_LOW_LATENCY, KEY_OPERATING_RATE máximo, KEY_PRIORITY = 0
 * e descarte automático de frames antigos se mais de 1 quadro já estiver pronto na fila.
 */
class LowLatencyVideoDecoder(
    private val surface: Surface,
    private val metrics: StreamMetrics,
    private val width: Int = 1920,
    private val height: Int = 1080
) {
    companion object {
        private const val TAG = "LowLatencyVideoDecoder"
        private const val MIME_AVC = MediaFormat.MIMETYPE_VIDEO_AVC
    }

    private var codec: MediaCodec? = null
    private val bufferInfo = MediaCodec.BufferInfo()
    @Volatile private var started = false
    @Volatile var latencyMode: Int = 0 // 0=Zero, 1=Equilibrado, 2=Estável

    fun start() {
        if (started) return
        val format = MediaFormat.createVideoFormat(MIME_AVC, width, height).apply {
            setInteger(MediaFormat.KEY_PRIORITY, 0) // tempo real
            setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
            }
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, width * height)
        }

        val decoder = MediaCodec.createDecoderByType(MIME_AVC)
        decoder.configure(format, surface, null, 0)
        decoder.start()
        codec = decoder
        started = true
        Log.i(TAG, "MediaCodec AVC iniciado (${width}x$height, zero-copy ultra-low-latency)")
    }

    /**
     * Submete uma unidade H.264 (Annex-B) imediatamente ao decodificador e drena saídas
     * renderizando sempre o frame mais recente (evita acúmulo de delay).
     */
    fun decodeFrame(data: ByteArray, offset: Int, length: Int, ptsUs: Long) {
        val decoder = codec ?: return
        if (!started || length <= 0) return

        val submitNs = System.nanoTime()
        val inputTimeoutUs = if (latencyMode == 0) 0L else 2_000L
        try {
            val inIndex = decoder.dequeueInputBuffer(inputTimeoutUs)
            if (inIndex >= 0) {
                val inputBuffer = decoder.getInputBuffer(inIndex)
                if (inputBuffer != null) {
                    inputBuffer.clear()
                    inputBuffer.put(data, offset, length)
                    decoder.queueInputBuffer(inIndex, 0, length, ptsUs, 0)
                }
            }

            // Drena todos os frames prontos e renderiza apenas o último (buffer quase zero)
            var latestOutIndex = -1
            while (true) {
                val outIndex = decoder.dequeueOutputBuffer(bufferInfo, 0L)
                when {
                    outIndex >= 0 -> {
                        if (latestOutIndex >= 0) {
                            decoder.releaseOutputBuffer(latestOutIndex, false)
                        }
                        latestOutIndex = outIndex
                    }
                    outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                        val outFormat = decoder.outputFormat
                        val w = outFormat.getInteger(MediaFormat.KEY_WIDTH)
                        val h = outFormat.getInteger(MediaFormat.KEY_HEIGHT)
                        metrics.onResolutionChanged(w, h)
                        Log.i(TAG, "Resolução do stream: ${w}x$h")
                    }
                    else -> break
                }
            }

            if (latestOutIndex >= 0) {
                decoder.releaseOutputBuffer(latestOutIndex, true)
                metrics.onFrameDecoded(System.nanoTime() - submitNs)
            }
        } catch (e: Exception) {
            Log.w(TAG, "Erro ao decodificar frame: ${e.message}")
        }
    }

    fun release() {
        started = false
        try {
            codec?.stop()
            codec?.release()
        } catch (_: Exception) {}
        codec = null
    }
}
