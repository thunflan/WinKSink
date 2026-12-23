package com.lumadesk.media

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.Process
import android.util.Log
import android.view.Choreographer
import android.view.Surface
import com.lumadesk.stats.StreamMetrics
import java.nio.ByteBuffer
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap

/**
 * Decodificador de vídeo de hardware (H.264 / HEVC) inspirado no Moonlight Android:
 *
 * 1) Seleção inteligente do melhor decoder HW (`c2.*` / `FEATURE_LowLatency`) via `createByCodecName`.
 * 2) Chaves vendor de baixa latência (Qualcomm `vendor.qti-ext-dec-low-latency.enable` e
 *    `vendor.qti-ext-dec-picture-order.enable`, MediaTek/RTC, HiSilicon) com fallback seguro.
 * 3) `Surface.setFrameRate` (API 30+/31+) alinhando o refresh do painel ao FPS do stream.
 * 4) Frame Pacing em 3 modos:
 *    - Modo 0 (Zero): `releaseOutputBuffer(idx, System.nanoTime())` — latência mínima absoluta.
 *    - Modo 1 (Equilibrado): `Choreographer` em thread dedicada + fila curta de 2 buffers
 *      eliminando microstutter (ex: 60 FPS em tela 120/144 Hz).
 *    - Modo 2 (Estável): `releaseOutputBuffer(idx, 0L)` — suavidade máxima sem descartes.
 */
class LowLatencyVideoDecoder(
    private val surface: Surface,
    private val metrics: StreamMetrics,
    private val codecMime: String = MediaFormat.MIMETYPE_VIDEO_AVC,
    private val width: Int = 1920,
    private val height: Int = 1080,
    private val targetFps: Int = 60,
    private val onKeyframeNeeded: (() -> Unit)? = null
) {
    companion object {
        private const val TAG = "LumaVideoDecoder"
        private const val CONFIG_TIMEOUT_US = 35_000L
        private const val KEYFRAME_TIMEOUT_US = 35_000L
        private const val FRAME_TIMEOUT_US = 35_000L
        private const val OUTPUT_POLL_TIMEOUT_US = 10_000L
        private const val PACING_QUEUE_LIMIT = 2

        private val VENDOR_LOW_LATENCY_KEYS = listOf(
            "vendor.qti-ext-dec-low-latency.enable",
            "vendor.rtc-ext-dec-low-latency.enable",
            "vendor.low-latency.enable",
            "vendor.hisi-ext-low-latency-video-dec.video-scene-for-low-latency-req"
        )

        fun mimeForCodec(codec: String): String =
            if (codec.equals("hevc", ignoreCase = true) || codec.equals("h265", ignoreCase = true)) {
                MediaFormat.MIMETYPE_VIDEO_HEVC
            } else {
                MediaFormat.MIMETYPE_VIDEO_AVC
            }

        fun isHardwareHevcSupported(): Boolean =
            findBestHardwareDecoder(MediaFormat.MIMETYPE_VIDEO_HEVC) != null

        private fun findBestHardwareDecoder(mime: String): MediaCodecInfo? {
            return try {
                val list = MediaCodecList(MediaCodecList.REGULAR_CODECS)
                val candidates = list.codecInfos.filter { info ->
                    !info.isEncoder &&
                        info.supportedTypes.any { it.equals(mime, ignoreCase = true) } &&
                        isHardwareAccelerated(info)
                }
                if (candidates.isEmpty()) return null

                // Prioridade estilo Moonlight: FEATURE_LowLatency > Codec2 (c2.*) > Qualcomm/Vendor HW
                candidates.maxByOrNull { info ->
                    var score = 0
                    val name = info.name.lowercase()
                    if (supportsLowLatencyFeature(info, mime)) score += 100
                    if (name.startsWith("c2.")) score += 40
                    if (name.contains("qti") || name.contains("qcom")) score += 20
                    if (name.contains("low_latency") || name.contains("lowlatency")) score += 15
                    if (name.contains("secure") || name.contains("drm")) score -= 200
                    score
                }
            } catch (_: Exception) {
                null
            }
        }

        private fun supportsLowLatencyFeature(info: MediaCodecInfo, mime: String): Boolean {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return false
            return try {
                info.getCapabilitiesForType(mime)
                    .isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency)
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

    private data class QueuedOutput(val index: Int, val ptsUs: Long)

    private val stateLock = Any()
    private val inputLock = Any()
    @Volatile private var codec: MediaCodec? = null
    @Volatile private var started = false
    @Volatile var latencyMode: Int = 0 // 0=Zero, 1=Equilibrado (Choreographer), 2=Estável
    @Volatile private var waitingForKeyframe = true
    @Volatile private var lastIdrRequestMs = 0L

    private var outputThread: Thread? = null
    private var choreographerThread: HandlerThread? = null
    private var choreographerHandler: Handler? = null
    private val pacingQueue = ArrayBlockingQueue<QueuedOutput>(PACING_QUEUE_LIMIT + 1)
    private val submitTimesNs = ConcurrentHashMap<Long, Long>()
    private var lastChoreographerRenderNs = 0L

    fun start(): Boolean = synchronized(stateLock) {
        if (started) return true
        return try {
            applySurfaceFrameRate()

            val bestInfo = findBestHardwareDecoder(codecMime)
            val decoder = if (bestInfo != null) {
                MediaCodec.createByCodecName(bestInfo.name)
            } else {
                MediaCodec.createDecoderByType(codecMime)
            }
            val selectedName = bestInfo?.name ?: decoder.name

            val configured = configureWithFallback(decoder, bestInfo, selectedName)
            if (!configured) {
                try { decoder.release() } catch (_: Exception) {}
                return false
            }

            decoder.start()
            codec = decoder
            started = true
            waitingForKeyframe = true
            pacingQueue.clear()
            submitTimesNs.clear()
            lastChoreographerRenderNs = 0L

            metrics.onDecoderSelected(selectedName)
            com.lumadesk.stats.DiagLog.onDecoderStarted(selectedName)
            startChoreographerPacer(decoder)

            outputThread = Thread({ runOutputLoop(decoder) }, "LumaVideoOutput").apply {
                priority = Thread.MAX_PRIORITY
                isDaemon = true
                start()
            }

            Log.i(TAG, "Decoder ativo: $selectedName ($codecMime ${width}x$height @ ${targetFps}fps)")
            true
        } catch (e: Exception) {
            Log.e(TAG, "Falha ao iniciar decoder ($codecMime): ${e.message}", e)
            com.lumadesk.stats.DiagLog.error("DEC", "Falha iniciar $codecMime: ${e.message}")
            codec = null
            started = false
            false
        }
    }

    private fun configureWithFallback(
        decoder: MediaCodec,
        info: MediaCodecInfo?,
        codecName: String
    ): Boolean {
        val safeW = width.coerceAtLeast(16)
        val safeH = height.coerceAtLeast(16)
        val supportedVendor = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            try { decoder.supportedVendorParameters.toSet() } catch (_: Exception) { emptySet() }
        } else emptySet()

        // Tentativa 0: KEY_LOW_LATENCY + vendor keys suportadas (Qualcomm/Moonlight)
        // Tentativa 1: apenas KEY_LOW_LATENCY + KEY_OPERATING_RATE
        // Tentativa 2: formato básico garantido
        for (attempt in 0..2) {
            try {
                val format = MediaFormat.createVideoFormat(codecMime, safeW, safeH).apply {
                    setInteger(MediaFormat.KEY_PRIORITY, 0)
                    setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, (safeW * safeH).coerceAtLeast(2 * 1024 * 1024))
                    if (attempt <= 1) {
                        setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                            setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                        }
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                            setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                        }
                    }
                    if (attempt == 0) {
                        applyVendorLowLatencyKeys(this, codecName, info, supportedVendor)
                    }
                }
                decoder.configure(format, surface, null, 0)
                return true
            } catch (e: Exception) {
                Log.w(TAG, "Tentativa $attempt de configure($codecName) falhou: ${e.message}")
                try { decoder.reset() } catch (_: Exception) {}
            }
        }
        return false
    }

    private fun applyVendorLowLatencyKeys(
        format: MediaFormat,
        codecName: String,
        info: MediaCodecInfo?,
        supportedVendor: Set<String>
    ) {
        val lower = codecName.lowercase()
        // Se o decoder já declara FEATURE_LowLatency oficial, aplicamos vendor keys apenas se listadas em supportedVendor
        if (supportedVendor.isNotEmpty()) {
            for (key in VENDOR_LOW_LATENCY_KEYS) {
                if (supportedVendor.contains(key)) {
                    format.setInteger(key, 1)
                }
            }
            if (supportedVendor.contains("vendor.qti-ext-dec-picture-order.enable")) {
                format.setInteger("vendor.qti-ext-dec-picture-order.enable", 1)
            }
            return
        }

        // Fallback para API 30 (Android 11) onde getSupportedVendorParameters ainda não existe
        if (info != null && supportsLowLatencyFeature(info, codecMime)) return
        if (lower.contains("qti") || lower.contains("qcom")) {
            format.setInteger("vendor.qti-ext-dec-low-latency.enable", 1)
            format.setInteger("vendor.qti-ext-dec-picture-order.enable", 1)
        }
    }

    private fun applySurfaceFrameRate() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R || !surface.isValid) return
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                surface.setFrameRate(
                    targetFps.coerceIn(30, 144).toFloat(),
                    Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                    Surface.CHANGE_FRAME_RATE_ONLY_IF_SEAMLESS
                )
            } else {
                surface.setFrameRate(
                    targetFps.coerceIn(30, 144).toFloat(),
                    Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE
                )
            }
        } catch (_: Exception) {}
    }

    private fun startChoreographerPacer(decoder: MediaCodec) {
        val ht = HandlerThread(
            "LumaChoreographer",
            Process.THREAD_PRIORITY_DEFAULT + Process.THREAD_PRIORITY_MORE_FAVORABLE
        ).apply { start() }
        choreographerThread = ht
        val handler = Handler(ht.looper)
        choreographerHandler = handler

        val callback = object : Choreographer.FrameCallback {
            override fun doFrame(frameTimeNanos: Long) {
                if (!started || codec !== decoder) return
                val expectedDeltaNs = 800_000_000L / targetFps.coerceIn(30, 144)
                if (frameTimeNanos - lastChoreographerRenderNs >= expectedDeltaNs) {
                    val item = pacingQueue.poll()
                    if (item != null) {
                        try {
                            decoder.releaseOutputBuffer(item.index, frameTimeNanos)
                            lastChoreographerRenderNs = frameTimeNanos
                            recordDecodeLatency(item.ptsUs)
                        } catch (_: IllegalStateException) {
                            try { decoder.releaseOutputBuffer(item.index, false) } catch (_: Exception) {}
                        }
                    }
                }
                if (started && codec === decoder) {
                    Choreographer.getInstance().postFrameCallback(this)
                }
            }
        }

        handler.post {
            if (started && codec === decoder) {
                Choreographer.getInstance().postFrameCallback(callback)
            }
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
                        metrics.onFrameDropped()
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
                metrics.onFrameDropped()
                maybeRequestKeyframe()
            }
        } catch (e: Exception) {
            if (started) {
                Log.w(TAG, "Erro ao decodificar frame: ${e.message}")
                waitingForKeyframe = true
                metrics.onFrameDropped()
                maybeRequestKeyframe()
            }
        }
    }

    private fun runOutputLoop(decoder: MediaCodec) {
        val info = MediaCodec.BufferInfo()

        while (started && codec === decoder) {
            try {
                val outIndex = decoder.dequeueOutputBuffer(info, OUTPUT_POLL_TIMEOUT_US)
                when {
                    outIndex >= 0 -> {
                        if (latencyMode == 1) {
                            // Modo Equilibrado (Choreographer Frame Pacing — estilo Moonlight)
                            while (pacingQueue.size >= PACING_QUEUE_LIMIT) {
                                val stale = pacingQueue.poll() ?: break
                                try { decoder.releaseOutputBuffer(stale.index, false) } catch (_: Exception) {}
                                submitTimesNs.remove(stale.ptsUs)
                                metrics.onFrameDropped()
                            }
                            pacingQueue.offer(QueuedOutput(outIndex, info.presentationTimeUs))
                        } else {
                            // Drena fila caso tenha mais quadros prontos e pega o mais recente
                            var lastIdx = outIndex
                            var lastPts = info.presentationTimeUs
                            while (true) {
                                val nextIdx = decoder.dequeueOutputBuffer(info, 0L)
                                if (nextIdx >= 0) {
                                    decoder.releaseOutputBuffer(lastIdx, false)
                                    submitTimesNs.remove(lastPts)
                                    metrics.onFrameDropped()
                                    lastIdx = nextIdx
                                    lastPts = info.presentationTimeUs
                                } else {
                                    if (nextIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                                        handleFormatChanged(decoder)
                                    }
                                    break
                                }
                            }

                            if (latencyMode == 0) {
                                // Modo Zero: timestamp System.nanoTime() permite SurfaceFlinger trocar no mesmo Vsync
                                decoder.releaseOutputBuffer(lastIdx, System.nanoTime())
                            } else {
                                // Modo Estável: timestamp 0L garante apresentação sem descarte no SurfaceFlinger
                                decoder.releaseOutputBuffer(lastIdx, 0L)
                            }
                            recordDecodeLatency(lastPts)
                        }
                    }

                    outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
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

    private fun recordDecodeLatency(ptsUs: Long) {
        val startNs = submitTimesNs.remove(ptsUs)
        val decodeNs = if (startNs != null) (System.nanoTime() - startNs).coerceAtLeast(0L) else 0L
        metrics.onFrameDecoded(decodeNs)
        com.lumadesk.stats.DiagLog.onFrameDecoded()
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
        val ht = choreographerThread
        choreographerThread = null
        choreographerHandler = null
        val d = codec
        codec = null

        try { ht?.quitSafely() } catch (_: Exception) {}
        synchronized(inputLock) {
            while (true) {
                val item = pacingQueue.poll() ?: break
                try { d?.releaseOutputBuffer(item.index, false) } catch (_: Exception) {}
            }
            try { d?.stop() } catch (_: Exception) {}
            try { d?.release() } catch (_: Exception) {}
        }
        try { t?.join(250) } catch (_: Exception) {}
        try { ht?.join(200) } catch (_: Exception) {}
        submitTimesNs.clear()
    }
}
