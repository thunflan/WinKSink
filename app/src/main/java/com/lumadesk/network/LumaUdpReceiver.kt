package com.lumadesk.network

import android.util.Log
import com.lumadesk.protocol.LumaUdpReassembler
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress

/**
 * Receptor UDP :9003 com reconstrução XOR FEC (estilo Moonlight RtpVideoQueue).
 * Elimina o head-of-line blocking do TCP em redes Wi-Fi sem exigir portas abertas no Windows.
 */
class LumaUdpReceiver(
    private val port: Int = LumaUdpReassembler.DEFAULT_UDP_PORT,
    private val onVideoFrame: (frame: LumaUdpReassembler.AssembledFrame) -> Unit,
    private val onBytesReceived: (bytes: Int) -> Unit,
    private val onFramesDropped: (delta: Long) -> Unit
) {
    companion object {
        private const val TAG = "LumaUdpReceiver"
    }

    @Volatile private var running = false
    private var socket: DatagramSocket? = null
    private val reassembler = LumaUdpReassembler()

    fun resetReassembler() {
        reassembler.reset()
    }

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true
        reassembler.reset()

        try {
            val sock = DatagramSocket(null).apply {
                reuseAddress = true
                receiveBufferSize = 2 * 1024 * 1024 // 2 MB para absorver bursts de keyframes sem drop no kernel
                bind(InetSocketAddress(port))
            }
            socket = sock
            Log.i(TAG, "LumaUdpReceiver ouvindo em UDP :$port (FEC ativo)")

            val buf = ByteArray(2048)
            var lastDropped = 0L
            while (running && !sock.isClosed) {
                val pkt = DatagramPacket(buf, buf.size)
                sock.receive(pkt)
                val len = pkt.length
                if (len <= 0) continue
                onBytesReceived(len)

                val assembled = reassembler.onPacket(buf, len)
                val curDropped = reassembler.droppedFramesCount
                if (curDropped > lastDropped) {
                    onFramesDropped(curDropped - lastDropped)
                    lastDropped = curDropped
                }
                if (assembled != null) {
                    onVideoFrame(assembled)
                }
            }
        } catch (e: Exception) {
            if (running) Log.w(TAG, "LumaUdpReceiver encerrado: ${e.message}")
        } finally {
            stop()
        }
    }

    fun stop() {
        running = false
        try { socket?.close() } catch (_: Exception) {}
        socket = null
    }
}
