package com.wink.sink.media

import android.os.Process
import android.util.Log
import com.wink.sink.stats.StreamMetrics
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress

/**
 * Receptor RTP/UDP em thread dedicada de alta prioridade.
 * Remove cabeçalho RTP (12 bytes + extensões) e alimenta diretamente o MpegTsDemuxer.
 */
class UdpTsReceiver(
    private val port: Int,
    private val demuxer: MpegTsDemuxer,
    private val metrics: StreamMetrics,
    private val onSeverePacketLoss: () -> Unit
) {
    companion object {
        private const val TAG = "UdpTsReceiver"
        private const val RECV_BUFFER_BYTES = 1 * 1024 * 1024 // 1 MB para evitar perda em IDRs
    }

    @Volatile private var running = false
    private var socket: DatagramSocket? = null
    private var workerThread: Thread? = null
    private var lastSeq = -1

    fun start() {
        if (running) return
        running = true
        workerThread = Thread({
            Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_DISPLAY)
            try {
                val sock = DatagramSocket(null).apply {
                    reuseAddress = true
                    receiveBufferSize = RECV_BUFFER_BYTES
                    bind(InetSocketAddress(port))
                }
                socket = sock
                val buf = ByteArray(2048)
                val packet = DatagramPacket(buf, buf.size)
                Log.i(TAG, "Ouvindo RTP/MPEG-TS na porta UDP :$port")

                while (running) {
                    sock.receive(packet)
                    val len = packet.length
                    if (len <= 12) continue

                    // Sequence number RTP (bytes 2 e 3)
                    val seq = ((buf[2].toInt() and 0xFF) shl 8) or (buf[3].toInt() and 0xFF)
                    if (lastSeq >= 0) {
                        val delta = (seq - lastSeq - 1) and 0xFFFF
                        if (delta in 1..500) {
                            metrics.onPacketLoss(delta.toLong())
                            if (delta >= 15) {
                                onSeverePacketLoss()
                            }
                        }
                    }
                    lastSeq = seq

                    val csrcCount = buf[0].toInt() and 0x0F
                    val hasExtension = (buf[0].toInt() and 0x10) != 0
                    var rtpHeaderLen = 12 + csrcCount * 4
                    if (hasExtension && len >= rtpHeaderLen + 4) {
                        val extWords = ((buf[rtpHeaderLen + 2].toInt() and 0xFF) shl 8) or
                            (buf[rtpHeaderLen + 3].toInt() and 0xFF)
                        rtpHeaderLen += 4 + extWords * 4
                    }
                    if (len <= rtpHeaderLen) continue

                    val payloadLen = len - rtpHeaderLen
                    metrics.onVideoBytesReceived(payloadLen)
                    demuxer.feed(buf, rtpHeaderLen, payloadLen)
                }
            } catch (e: Exception) {
                if (running) {
                    Log.e(TAG, "Erro no receptor UDP: ${e.message}", e)
                }
            } finally {
                stop()
            }
        }, "WinK-UdpTsReceiver").apply { start() }
    }

    fun stop() {
        running = false
        try { socket?.close() } catch (_: Exception) {}
        socket = null
        workerThread = null
        lastSeq = -1
    }
}
