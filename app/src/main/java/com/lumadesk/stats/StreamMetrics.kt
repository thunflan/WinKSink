package com.lumadesk.stats

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class StreamStats(
    val fps: Int = 0,
    val bitrateMbps: Float = 0f,
    val decodeLatencyMs: Float = 0f,
    val rttMs: Int = 0,
    val width: Int = 0,
    val height: Int = 0,
    val codecName: String = "H.264",
    val transportLabel: String = "Wi-Fi"
) {
    val resolution: String
        get() = if (width > 0 && height > 0) "${width}x${height}" else "—"
}

class StreamMetrics {
    private val _stats = MutableStateFlow(StreamStats())
    val stats: StateFlow<StreamStats> = _stats.asStateFlow()

    @Volatile private var frameCount = 0
    @Volatile private var byteCount = 0L
    @Volatile private var lastWindowNs = System.nanoTime()
    @Volatile private var lastDecodeMs = 0f
    @Volatile private var rttMs = 0
    @Volatile private var width = 0
    @Volatile private var height = 0
    @Volatile private var codecName = "H.264"
    @Volatile private var transportLabel = "Wi-Fi"

    fun onVideoBytesReceived(bytes: Int) {
        byteCount += bytes
    }

    fun onRttUpdated(ms: Int) {
        if (ms >= 0) rttMs = ms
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
        frameCount++
        val ms = decodeDurationNs / 1_000_000f
        lastDecodeMs = if (lastDecodeMs == 0f) ms else (lastDecodeMs * 0.7f + ms * 0.3f)

        val now = System.nanoTime()
        val elapsedNs = now - lastWindowNs
        if (elapsedNs >= 1_000_000_000L) {
            val elapsedSec = elapsedNs / 1_000_000_000f
            val fps = (frameCount / elapsedSec).toInt()
            val mbps = (byteCount * 8f) / (elapsedSec * 1_000_000f)
            _stats.value = StreamStats(
                fps = fps,
                bitrateMbps = mbps,
                decodeLatencyMs = lastDecodeMs,
                rttMs = rttMs,
                width = width,
                height = height,
                codecName = codecName,
                transportLabel = transportLabel
            )
            frameCount = 0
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
            transportLabel = transportLabel,
            rttMs = rttMs
        )
    }

    fun reset() {
        frameCount = 0
        byteCount = 0L
        lastDecodeMs = 0f
        rttMs = 0
        width = 0
        height = 0
        codecName = "H.264"
        lastWindowNs = System.nanoTime()
        _stats.value = StreamStats(transportLabel = transportLabel)
    }
}
