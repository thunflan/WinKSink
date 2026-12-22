package com.wink.sink.media

import java.io.ByteArrayOutputStream

/**
 * Demuxer MPEG-TS enxuto para pacotes de 188 bytes.
 * Evita alocação pesada e entrega cada payload PES H.264 assim que o próximo PUSI chega.
 */
class MpegTsDemuxer(
    private val onVideoAccessUnit: (data: ByteArray, length: Int, ptsUs: Long) -> Unit,
    private val onAudioPayload: (data: ByteArray, offset: Int, length: Int) -> Unit
) {
    companion object {
        const val TS_PACKET_SIZE = 188
        private const val SYNC_BYTE: Byte = 0x47
        private const val DEFAULT_VIDEO_PID = 0x1011 // PID padrão WFD H.264
        private const val DEFAULT_AUDIO_PID = 0x1100 // PID padrão WFD LPCM/AAC
    }

    private var videoPid: Int = DEFAULT_VIDEO_PID
    private var audioPid: Int = DEFAULT_AUDIO_PID
    private val videoPesBuffer = ByteArrayOutputStream(256 * 1024)
    private var currentPtsUs: Long = 0L

    fun feed(buffer: ByteArray, offset: Int, length: Int) {
        var pos = offset
        val end = offset + length
        while (pos + TS_PACKET_SIZE <= end) {
            if (buffer[pos] != SYNC_BYTE) {
                pos++
                continue
            }
            parseTsPacket(buffer, pos)
            pos += TS_PACKET_SIZE
        }
    }

    private fun parseTsPacket(pkt: ByteArray, off: Int) {
        val b1 = pkt[off + 1].toInt() and 0xFF
        val b2 = pkt[off + 2].toInt() and 0xFF
        val b3 = pkt[off + 3].toInt() and 0xFF

        val pusi = (b1 and 0x40) != 0
        val pid = ((b1 and 0x1F) shl 8) or b2
        val adaptationControl = (b3 ushr 4) and 0x03

        var payloadOff = off + 4
        if (adaptationControl == 2 || adaptationControl == 0) return
        if (adaptationControl == 3) {
            val adaptLen = pkt[payloadOff].toInt() and 0xFF
            payloadOff += 1 + adaptLen
        }
        val payloadEnd = off + TS_PACKET_SIZE
        if (payloadOff >= payloadEnd) return

        when (pid) {
            videoPid -> handleVideoPayload(pkt, payloadOff, payloadEnd - payloadOff, pusi)
            audioPid -> handleAudioPayload(pkt, payloadOff, payloadEnd - payloadOff, pusi)
        }
    }

    private fun handleVideoPayload(pkt: ByteArray, off: Int, len: Int, pusi: Boolean) {
        if (pusi && videoPesBuffer.size() > 0) {
            val frameBytes = videoPesBuffer.toByteArray()
            onVideoAccessUnit(frameBytes, frameBytes.size, currentPtsUs)
            videoPesBuffer.reset()
        }

        if (pusi && len > 9 &&
            pkt[off] == 0.toByte() && pkt[off + 1] == 0.toByte() && pkt[off + 2] == 1.toByte()
        ) {
            val headerDataLen = pkt[off + 8].toInt() and 0xFF
            val esOff = off + 9 + headerDataLen
            currentPtsUs = System.nanoTime() / 1_000L
            if (esOff < off + len) {
                videoPesBuffer.write(pkt, esOff, (off + len) - esOff)
            }
        } else {
            videoPesBuffer.write(pkt, off, len)
        }
    }

    private fun handleAudioPayload(pkt: ByteArray, off: Int, len: Int, pusi: Boolean) {
        if (pusi && len > 9 &&
            pkt[off] == 0.toByte() && pkt[off + 1] == 0.toByte() && pkt[off + 2] == 1.toByte()
        ) {
            val headerDataLen = pkt[off + 8].toInt() and 0xFF
            val esOff = off + 9 + headerDataLen
            if (esOff < off + len) {
                onAudioPayload(pkt, esOff, (off + len) - esOff)
            }
        } else {
            onAudioPayload(pkt, off, len)
        }
    }

    fun reset() {
        videoPesBuffer.reset()
    }
}
