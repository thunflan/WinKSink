package com.wink.sink.media

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.util.Log

/**
 * Reprodutor condicional de áudio Miracast (LPCM 48kHz estéreo no MVP).
 * Desligado por padrão: quando desativado, nenhum AudioTrack ou buffer é alocado.
 */
class OptionalAudioPlayer {
    companion object {
        private const val TAG = "OptionalAudioPlayer"
        private const val SAMPLE_RATE = 48_000
    }

    @Volatile private var enabled = false
    private var audioTrack: AudioTrack? = null

    fun setEnabled(enable: Boolean) {
        if (enabled == enable) return
        enabled = enable
        if (enable) {
            startTrack()
        } else {
            release()
        }
    }

    fun isEnabled(): Boolean = enabled

    private fun startTrack() {
        val minBuf = AudioTrack.getMinBufferSize(
            SAMPLE_RATE,
            AudioFormat.CHANNEL_OUT_STEREO,
            AudioFormat.ENCODING_PCM_16BIT
        )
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
                    .setSampleRate(SAMPLE_RATE)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                    .build()
            )
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .setBufferSizeInBytes(minBuf)
            .build()
            .also { it.play() }
        Log.i(TAG, "AudioTrack low-latency ativado (buffer=${minBuf}B)")
    }

    fun writePcm(data: ByteArray, offset: Int, length: Int) {
        if (!enabled) return
        audioTrack?.write(data, offset, length, AudioTrack.WRITE_NON_BLOCKING)
    }

    fun release() {
        try {
            audioTrack?.stop()
            audioTrack?.release()
        } catch (_: Exception) {}
        audioTrack = null
    }
}
