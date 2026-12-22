package com.wink.sink.network

import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket

/**
 * Servidor TCP ultra-simples (porta 9000, TCP_NODELAY) para receber stream H.264 Annex-B
 * direto do WinKSinkSender (Windows portátil sem ADM).
 *
 * Sem buffer de player: cada NAL/Access Unit é entregue imediatamente ao MediaCodec zero-copy.
 */
class DirectStreamServer(
    private val port: Int = DEFAULT_PORT,
    private val onClientConnected: (host: String) -> Unit,
    private val onClientDisconnected: (reason: String) -> Unit
) {
    companion object {
        const val TAG = "DirectStreamServer"
        const val DEFAULT_PORT = 9000

        fun getLocalIpv4(): String {
            return try {
                val interfaces = NetworkInterface.getNetworkInterfaces()
                while (interfaces.hasMoreElements()) {
                    val nif = interfaces.nextElement()
                    if (!nif.isUp || nif.isLoopback) continue
                    val addrs = nif.inetAddresses
                    while (addrs.hasMoreElements()) {
                        val addr = addrs.nextElement()
                        if (addr is Inet4Address && !addr.isLoopbackAddress) {
                            return addr.hostAddress ?: continue
                        }
                    }
                }
                "127.0.0.1"
            } catch (_: Exception) {
                "127.0.0.1"
            }
        }
    }

    @Volatile private var running = false
    @Volatile private var latencyMode: Int = 0 // 0=Zero, 1=Equilibrado, 2=Estável
    @Volatile private var frameListener: ((data: ByteArray, length: Int, ptsUs: Long) -> Unit)? = null
    @Volatile private var bytesListener: ((bytes: Int) -> Unit)? = null

    private var serverSocket: ServerSocket? = null
    private var clientSocket: Socket? = null

    fun setLatencyMode(mode: Int) {
        latencyMode = mode.coerceIn(0, 2)
        val bufBytes = when (latencyMode) {
            0 -> 32 * 1024
            1 -> 64 * 1024
            else -> 192 * 1024
        }
        try { clientSocket?.receiveBufferSize = bufBytes } catch (_: Exception) {}
    }

    fun setListeners(
        onFrame: ((data: ByteArray, length: Int, ptsUs: Long) -> Unit)?,
        onBytes: ((bytes: Int) -> Unit)? = null
    ) {
        frameListener = onFrame
        bytesListener = onBytes
    }

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true

        try {
            val initialBuf = when (latencyMode) {
                0 -> 32 * 1024
                1 -> 64 * 1024
                else -> 192 * 1024
            }
            val server = ServerSocket().apply {
                reuseAddress = true
                receiveBufferSize = initialBuf
                bind(InetSocketAddress(port))
            }
            serverSocket = server
            Log.i(TAG, "Aguardando WinKSinkSender em TCP :$port (buf=${initialBuf / 1024}KB)...")

            while (running) {
                val sock = server.accept()
                sock.tcpNoDelay = true
                sock.receiveBufferSize = when (latencyMode) {
                    0 -> 32 * 1024
                    1 -> 64 * 1024
                    else -> 192 * 1024
                }
                clientSocket = sock
                val host = sock.inetAddress?.hostAddress ?: "windows"
                Log.i(TAG, "Windows conectado: $host")
                onClientConnected(host)

                readAnnexBStream(sock.getInputStream())
                try { sock.close() } catch (_: Exception) {}
                clientSocket = null
                if (running) {
                    onClientDisconnected("Windows desconectou")
                }
            }
        } catch (e: Exception) {
            if (running) {
                Log.e(TAG, "Erro no servidor DirectStream: ${e.message}", e)
                onClientDisconnected("Erro: ${e.message}")
            }
        } finally {
            stop()
        }
    }

    /**
     * Lê o stream contínuo H.264 Annex-B e despacha cada NAL unit imediatamente
     * ao encontrar o próximo start code (00 00 01 ou 00 00 00 01).
     */
    private fun readAnnexBStream(input: InputStream) {
        val readBuf = ByteArray(8 * 1024)
        val nalBuf = ByteArrayOutputStream(128 * 1024)
        var zeroCount = 0
        var hasStarted = false

        try {
            while (running) {
                val n = input.read(readBuf)
                if (n <= 0) break
                bytesListener?.invoke(n)

                var i = 0
                var chunkStart = 0
                while (i < n) {
                    val b = readBuf[i].toInt() and 0xFF
                    if (b == 0) {
                        zeroCount++
                    } else if (b == 1 && zeroCount >= 2) {
                        val scLen = if (zeroCount >= 3) 4 else 3
                        val beforeSc = i - scLen + 1
                        if (hasStarted) {
                            if (beforeSc > chunkStart) {
                                nalBuf.write(readBuf, chunkStart, beforeSc - chunkStart)
                            }
                            if (nalBuf.size() > 0) {
                                val raw = nalBuf.toByteArray()
                                frameListener?.invoke(raw, raw.size, System.nanoTime() / 1_000L)
                            }
                            nalBuf.reset()
                        }
                        // Garante prefixo Annex-B 00 00 00 01 no próximo NAL
                        nalBuf.write(0)
                        nalBuf.write(0)
                        nalBuf.write(0)
                        nalBuf.write(1)
                        hasStarted = true
                        chunkStart = i + 1
                        zeroCount = 0
                    } else {
                        zeroCount = 0
                    }
                    i++
                }

                if (hasStarted && chunkStart < n) {
                    nalBuf.write(readBuf, chunkStart, n - chunkStart)
                }
            }
        } catch (e: Exception) {
            Log.w(TAG, "Stream encerrado: ${e.message}")
        }
    }

    fun stop() {
        running = false
        try { clientSocket?.close() } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        clientSocket = null
        serverSocket = null
    }
}
