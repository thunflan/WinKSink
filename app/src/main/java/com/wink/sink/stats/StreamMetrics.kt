package com.wink.sink.stats

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class StreamStats(
    val fps: Int = 0,
    val bitrateMbps: Float = 0f,
    val decodeLatencyMs: Float = 0f,
    val lostPackets: Long = 0L,
    val resolution: String = "—"
)

class StreamMetrics {
    private val _stats = MutableStateFlow(StreamStats())
    val stats: StateFlow<StreamStats> = _stats.asStateFlow()

    @Volatile private var frameCount = 0
    @Volatile private var byteCount = 0L
    @Volatile private var lastWindowNs = System.nanoTime()
    @Volatile private var lostPackets = 0L
    @Volatile private var lastDecodeMs = 0f
    @Volatile private var resolution = "—"

    fun onVideoBytesReceived(bytes: Int) {
        byteCount += bytes
    }

    fun onPacketLoss(delta: Long) {
        lostPackets += delta
    }

    fun onResolutionChanged(width: Int, height: Int) {
        resolution = "${width}x${height}"
    }

    fun onFrameDecoded(decodeDurationNs: Long) {
        frameCount++
        lastDecodeMs = decodeDurationNs / 1_000_000f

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
                lostPackets = lostPackets,
                resolution = resolution
            )
            frameCount = 0
            byteCount = 0L
            lastWindowNs = now
        }
    }

    fun reset() {
        frameCount = 0
        byteCount = 0L
        lostPackets = 0L
        lastDecodeMs = 0f
        resolution = "—"
        lastWindowNs = System.nanoTime()
        _stats.value = StreamStats()
    }
}
