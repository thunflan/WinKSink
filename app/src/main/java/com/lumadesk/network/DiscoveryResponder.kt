package com.lumadesk.network

import android.os.Build
import android.util.Log
import com.lumadesk.media.LowLatencyVideoDecoder
import com.lumadesk.protocol.LumaFrameProtocol
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress

/**
 * Responde unicast às sondas UDP enviadas pelo LumaDesk.exe no Windows (Zero-ADM,
 * pois o Windows envia de uma porta efêmera e recebe a resposta stateful sem prompt de firewall).
 */
class DiscoveryResponder(
    private val port: Int = LumaFrameProtocol.DEFAULT_DISCOVERY_PORT,
    private val screenSizeProvider: () -> String
) {
    companion object {
        private const val TAG = "LumaDiscovery"
    }

    @Volatile private var running = false
    private var socket: DatagramSocket? = null

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true
        val hevcSupported = if (LowLatencyVideoDecoder.isHardwareHevcSupported()) 1 else 0
        val deviceName = "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}"
            .replace('|', ' ')
            .trim()
            .ifEmpty { "Android Tablet" }

        try {
            val sock = DatagramSocket(null).apply {
                reuseAddress = true
                broadcast = true
                bind(InetSocketAddress(port))
            }
            socket = sock
            Log.i(TAG, "DiscoveryResponder ativo em UDP :$port ($deviceName, hevc=$hevcSupported)")

            val recvBuf = ByteArray(256)
            while (running && !sock.isClosed) {
                val packet = DatagramPacket(recvBuf, recvBuf.size)
                sock.receive(packet)
                val msg = String(packet.data, packet.offset, packet.length, Charsets.UTF_8).trim()
                if (msg == LumaFrameProtocol.DISCOVER_REQUEST) {
                    val replyText = listOf(
                        LumaFrameProtocol.DISCOVER_RESPONSE_PREFIX,
                        deviceName,
                        LumaFrameProtocol.DEFAULT_MEDIA_PORT.toString(),
                        LumaFrameProtocol.DEFAULT_CONTROL_PORT.toString(),
                        screenSizeProvider(),
                        hevcSupported.toString()
                    ).joinToString("|")
                    val bytes = replyText.toByteArray(Charsets.UTF_8)
                    val reply = DatagramPacket(bytes, bytes.size, packet.address, packet.port)
                    sock.send(reply)
                }
            }
        } catch (e: Exception) {
            if (running) Log.w(TAG, "DiscoveryResponder encerrado: ${e.message}")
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
