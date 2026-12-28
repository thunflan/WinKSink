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
    private val onFramesDropped: (delta: Long) -> Unit,
    private val onUdpVerified: () -> Unit = {}
) {
    companion object {
        private const val TAG = "LumaUdpReceiver"
        const val UDP_PROBE_MAGIC = "LUMADESK_UDP_PROBE"
    }

    @Volatile private var running = false
    @Volatile private var lastVerifyNotifyMs = 0L
    @Volatile private var allowedRemoteIp: String? = null
    private var socket: DatagramSocket? = null
    private val reassembler = LumaUdpReassembler()

    fun setAllowedRemoteIp(ip: String?) {
        allowedRemoteIp = ip
    }

    fun resetReassembler() {
        reassembler.reset()
        lastVerifyNotifyMs = 0L
    }

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true
        reassembler.reset()

        try {
            var sock: DatagramSocket? = null
            for (attempt in 1..3) {
                try {
                    sock = DatagramSocket(null).apply {
                        reuseAddress = true
                        receiveBufferSize = 2 * 1024 * 1024 // 2 MB para absorver bursts de keyframes sem drop no kernel
                        bind(InetSocketAddress("0.0.0.0", port))
                    }
                    break
                } catch (_: java.net.BindException) {
                    if (attempt < 3) kotlinx.coroutines.delay(250)
                }
            }
            if (sock == null) {
                Log.w(TAG, "Porta UDP :$port indisponível; vídeo seguirá via TCP.")
                com.lumadesk.stats.DiagLog.error("UDP", "Porta :$port ocupada (fallback TCP)")
                return@withContext
            }
            socket = sock
            Log.i(TAG, "LumaUdpReceiver ouvindo em UDP :$port (FEC ativo)")
            com.lumadesk.stats.DiagLog.log("UDP", "Ouvindo vídeo FEC em UDP :$port")

            val buf = ByteArray(2048)
            var lastDropped = 0L
            while (running && !sock.isClosed) {
                try {
                    val pkt = DatagramPacket(buf, buf.size)
                    sock.receive(pkt)
                    val len = pkt.length
                    if (len <= 0) continue

                    // Segurança: só aceita pacotes UDP do IP autenticado na sessão ativa
                    val expectedIp = allowedRemoteIp
                    val senderIp = pkt.address?.hostAddress
                    if (expectedIp.isNullOrEmpty() || senderIp != expectedIp) {
                        continue
                    }

                    // Confirmação de entrega UDP (permite ao Windows ativar UDP+FEC só quando comprovadamente entrega!)
                    val now = System.currentTimeMillis()
                    if (len == UDP_PROBE_MAGIC.length &&
                        String(buf, 0, len, Charsets.UTF_8) == UDP_PROBE_MAGIC
                    ) {
                        if (now - lastVerifyNotifyMs >= 1000L) {
                            lastVerifyNotifyMs = now
                            com.lumadesk.stats.DiagLog.log("UDP", "Sonda UDP :$port confirmada!")
                            onUdpVerified()
                        }
                        continue
                    }

                    onBytesReceived(len)
                    com.lumadesk.stats.DiagLog.onUdpPacket()
                    if (now - lastVerifyNotifyMs >= 2000L) {
                        lastVerifyNotifyMs = now
                        onUdpVerified()
                    }

                    val assembled = reassembler.onPacket(buf, len)
                    val curDropped = reassembler.droppedFramesCount
                    if (curDropped > lastDropped) {
                        onFramesDropped(curDropped - lastDropped)
                        lastDropped = curDropped
                    }
                    if (assembled != null) {
                        onVideoFrame(assembled)
                    }
                } catch (pktErr: Exception) {
                    if (!running || sock.isClosed) break
                    Log.w(TAG, "Pacote UDP ignorado: ${pktErr.message}")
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
