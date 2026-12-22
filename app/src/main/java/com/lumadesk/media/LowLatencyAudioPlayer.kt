package com.lumadesk.media

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.util.Log

/**
 * Reprodutor de áudio PCM 48 kHz estéreo de baixíssima latência via AudioTrack.
 * Desligado por padrão ou via toggle do usuário; não aloca buffer quando inativo.
 */
class LowLatencyAudioPlayer {
    companion object {
        private const val TAG = "LumaAudioPlayer"
        const val SAMPLE_RATE = 48_000
    }

    private val lock = Any()
    @Volatile private var enabled = false
    private var audioTrack: AudioTrack? = null
    private var activeSampleRate = SAMPLE_RATE
    private var activeChannels = 2

    fun setEnabled(enable: Boolean) = synchronized(lock) {
        if (enabled == enable) return
        enabled = enable
        if (enable) {
            startTrack(activeSampleRate, activeChannels)
        } else {
            releaseInternal()
        }
    }

    fun configure(sampleRate: Int, channels: Int) = synchronized(lock) {
        val safeRate = sampleRate.coerceIn(8_000, 96_000)
        val safeCh = if (channels == 1) 1 else 2
        if (safeRate == activeSampleRate && safeCh == activeChannels && audioTrack != null) return
        activeSampleRate = safeRate
        activeChannels = safeCh
        if (enabled) {
            releaseInternal()
            startTrack(safeRate, safeCh)
        }
    }

    fun isEnabled(): Boolean = enabled

    private fun startTrack(sampleRate: Int, channels: Int) {
        try {
            val channelMask = if (channels == 1) AudioFormat.CHANNEL_OUT_MONO else AudioFormat.CHANNEL_OUT_STEREO
            val minBuf = AudioTrack.getMinBufferSize(
                sampleRate,
                channelMask,
                AudioFormat.ENCODING_PCM_16BIT
            )
            if (minBuf <= 0) return

            // Buffer enxuto (~40 ms máx) para nunca descolar do vídeo
            val targetBuf = (minBuf * 2).coerceAtMost((sampleRate * channels * 2 * 40) / 1000).coerceAtLeast(minBuf)

            audioTrack = AudioTrack.Builder()
                .setAudioAttributes(
                    AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_MEDIA)
                        .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE)
                        .build()
                )
                .setAudioFormat(
                    AudioFormat.Builder()
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                        .setSampleRate(sampleRate)
                        .setChannelMask(channelMask)
                        .build()
                )
                .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                .setBufferSizeInBytes(targetBuf)
                .build()
                .also { it.play() }
            Log.i(TAG, "AudioTrack ativo (${sampleRate}Hz ${channels}ch, buf=${targetBuf}B)")
        } catch (e: Exception) {
            Log.w(TAG, "Falha ao iniciar AudioTrack: ${e.message}")
            audioTrack = null
        }
    }

    fun writePcm(data: ByteArray, offset: Int, length: Int) {
        if (!enabled || length <= 0) return
        val track = synchronized(lock) { audioTrack } ?: return
        try {
            track.write(data, offset, length, AudioTrack.WRITE_NON_BLOCKING)
        } catch (_: Exception) {}
    }

    fun release() = synchronized(lock) {
        releaseInternal()
    }

    private fun releaseInternal() {
        try {
            audioTrack?.pause()
            audioTrack?.flush()
            audioTrack?.stop()
            audioTrack?.release()
        } catch (_: Exception) {}
        audioTrack = null
    }
}
