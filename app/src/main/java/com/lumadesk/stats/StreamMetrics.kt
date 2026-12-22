package com.lumadesk.stats

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.Arrays

data class StreamStats(
    val fps: Int = 0,
    val receivedFps: Int = 0,
    val bitrateMbps: Float = 0f,
    val decodeLatencyMs: Float = 0f,
    val decodeP95Ms: Float = 0f,
    val rttMs: Int = 0,
    val droppedFrames: Long = 0L,
    val fecRecovered: Long = 0L,
    val width: Int = 0,
    val height: Int = 0,
    val codecName: String = "H.264",
    val decoderName: String = "HW",
    val transportLabel: String = "Wi-Fi"
) {
    val resolution: String
        get() = if (width > 0 && height > 0) "${width}x${height}" else "—"
}

/**
 * Telemetria real inspirada no plano de instrumentação do Moonlight/spacedesk:
 * mede separadamente FPS recebido vs FPS renderizado, P50 e P95 de decodificação,
 * RTT, quedas de quadro, recuperações FEC e nome real do decoder MediaCodec ativo.
 */
class StreamMetrics {
    private val _stats = MutableStateFlow(StreamStats())
    val stats: StateFlow<StreamStats> = _stats.asStateFlow()

    private val sampleLock = Any()
    private val decodeSamplesMs = FloatArray(128)
    private var sampleCount = 0

    @Volatile private var renderedCount = 0
    @Volatile private var receivedCount = 0
    @Volatile private var byteCount = 0L
    @Volatile private var droppedFrames = 0L
    @Volatile private var fecRecovered = 0L
    @Volatile private var lastWindowNs = System.nanoTime()
    @Volatile private var rttMs = 0
    @Volatile private var width = 0
    @Volatile private var height = 0
    @Volatile private var codecName = "H.264"
    @Volatile private var decoderName = "HW"
    @Volatile private var transportLabel = "Wi-Fi"

    fun onVideoBytesReceived(bytes: Int) {
        byteCount += bytes
    }

    fun onFrameReceived(recoveredByFec: Boolean = false) {
        receivedCount++
        if (recoveredByFec) fecRecovered++
    }

    fun onFrameDropped(count: Long = 1L) {
        droppedFrames += count
    }

    fun onRttUpdated(ms: Int) {
        if (ms >= 0) rttMs = ms
    }

    fun onDecoderSelected(name: String) {
        decoderName = name
        publishImmediate()
    }

    fun onStreamInfo(w: Int, h: Int, codec: String) {
        width = w
        height = h
        codecName = if (codec.equals("hevc", ignoreCase = true)) "HEVC" else "H.264"
        publishImmediate()
    }

    fun onResolutionChanged(w: Int, h: Int) {
        width = w
        height = h
        publishImmediate()
    }

    fun onTransportChanged(label: String) {
        transportLabel = label
        publishImmediate()
    }

    fun onFrameDecoded(decodeDurationNs: Long) {
        renderedCount++
        val ms = (decodeDurationNs / 1_000_000f).coerceIn(0f, 500f)
        synchronized(sampleLock) {
            if (sampleCount < decodeSamplesMs.size) {
                decodeSamplesMs[sampleCount++] = ms
            }
        }

        val now = System.nanoTime()
        val elapsedNs = now - lastWindowNs
        if (elapsedNs >= 1_000_000_000L) {
            val elapsedSec = elapsedNs / 1_000_000_000f
            val fps = (renderedCount / elapsedSec).toInt()
            val rxFps = (receivedCount / elapsedSec).toInt()
            val mbps = (byteCount * 8f) / (elapsedSec * 1_000_000f)

            var p50 = 0f
            var p95 = 0f
            synchronized(sampleLock) {
                if (sampleCount > 0) {
                    val copy = decodeSamplesMs.copyOf(sampleCount)
                    Arrays.sort(copy)
                    p50 = copy[(copy.size * 50 / 100).coerceIn(0, copy.lastIndex)]
                    p95 = copy[(copy.size * 95 / 100).coerceIn(0, copy.lastIndex)]
                }
                sampleCount = 0
            }

            _stats.value = StreamStats(
                fps = fps,
                receivedFps = rxFps,
                bitrateMbps = mbps,
                decodeLatencyMs = p50,
                decodeP95Ms = p95,
                rttMs = rttMs,
                droppedFrames = droppedFrames,
                fecRecovered = fecRecovered,
                width = width,
                height = height,
                codecName = codecName,
                decoderName = decoderName,
                transportLabel = transportLabel
            )
            renderedCount = 0
            receivedCount = 0
            byteCount = 0L
            lastWindowNs = now
        }
    }

    private fun publishImmediate() {
        val current = _stats.value
        _stats.value = current.copy(
            width = width,
            height = height,
            codecName = codecName,
            decoderName = decoderName,
            transportLabel = transportLabel,
            rttMs = rttMs,
            droppedFrames = droppedFrames,
            fecRecovered = fecRecovered
        )
    }

    fun reset() {
        renderedCount = 0
        receivedCount = 0
        byteCount = 0L
        droppedFrames = 0L
        fecRecovered = 0L
        rttMs = 0
        width = 0
        height = 0
        codecName = "H.264"
        synchronized(sampleLock) { sampleCount = 0 }
        lastWindowNs = System.nanoTime()
        _stats.value = StreamStats(transportLabel = transportLabel, decoderName = decoderName)
    }
}
