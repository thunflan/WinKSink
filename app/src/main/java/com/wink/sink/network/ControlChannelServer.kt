package com.wink.sink.network

import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.BufferedOutputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Locale
import java.util.concurrent.LinkedBlockingQueue

/**
 * Canal TCP de controle e entrada (porta 9001, TCP_NODELAY) Android -> Windows.
 * Envia eventos de mouse, touchpad/capa teclado, toque, teclado físico e comandos CFG.
 */
class ControlChannelServer(
    private val port: Int = DEFAULT_PORT
) {
    companion object {
        const val TAG = "ControlChannelServer"
        const val DEFAULT_PORT = 9001
    }

    @Volatile private var running = false
    @Volatile private var connected = false
    private var serverSocket: ServerSocket? = null
    private var clientSocket: Socket? = null
    private val sendQueue = LinkedBlockingQueue<String>(512)
    private var writerThread: Thread? = null

    fun isConnected(): Boolean = connected

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true

        try {
            val server = ServerSocket().apply {
                reuseAddress = true
                bind(InetSocketAddress(port))
            }
            serverSocket = server
            Log.i(TAG, "Aguardando canal de controle Windows em TCP :$port ...")

            while (running) {
                val sock = server.accept()
                sock.tcpNoDelay = true
                clientSocket = sock
                connected = true
                sendQueue.clear()
                Log.i(TAG, "Canal de controle conectado: ${sock.inetAddress?.hostAddress}")

                val out = BufferedOutputStream(sock.getOutputStream(), 1024)
                try {
                    while (running && !sock.isClosed) {
                        val msg = sendQueue.take()
                        if (msg.isEmpty()) break
                        out.write(msg.toByteArray(Charsets.UTF_8))
                        // Drena qualquer evento já na fila antes do flush para zero atraso
                        while (true) {
                            val next = sendQueue.poll() ?: break
                            if (next.isEmpty()) break
                            out.write(next.toByteArray(Charsets.UTF_8))
                        }
                        out.flush()
                    }
                } catch (e: Exception) {
                    Log.w(TAG, "Canal de controle encerrado: ${e.message}")
                } finally {
                    connected = false
                    try { sock.close() } catch (_: Exception) {}
                    clientSocket = null
                }
            }
        } catch (e: Exception) {
            if (running) Log.e(TAG, "Erro ControlChannelServer: ${e.message}", e)
        } finally {
            stop()
        }
    }

    private fun enqueue(line: String) {
        if (!connected) return
        if (!sendQueue.offer(line)) {
            // Se encher com movimentos antigos, descarta o mais antigo para manter resposta instantânea
            sendQueue.poll()
            sendQueue.offer(line)
        }
    }

    fun sendMouseMove(normX: Float, normY: Float) {
        val x = normX.coerceIn(0f, 1f)
        val y = normY.coerceIn(0f, 1f)
        enqueue(String.format(Locale.US, "MM %.4f %.4f\n", x, y))
    }

    fun sendMouseDown(button: Int) {
        enqueue("MD $button\n")
    }

    fun sendMouseUp(button: Int) {
        enqueue("MU $button\n")
    }

    fun sendMouseWheel(delta: Float) {
        enqueue(String.format(Locale.US, "MW %.2f\n", delta))
    }

    fun sendKeyDown(vkCode: Int) {
        if (vkCode > 0) enqueue("KD $vkCode\n")
    }

    fun sendKeyUp(vkCode: Int) {
        if (vkCode > 0) enqueue("KU $vkCode\n")
    }

    /**
     * Atualiza qualidade e latência ao vivo no Windows Sender.
     * @param latencyMode 0 = Zero Latência, 1 = Equilibrado, 2 = Estável
     */
    fun sendConfig(fps: Int, bitrate: String, latencyMode: Int, scalePercent: Int) {
        enqueue("CFG $fps $bitrate $latencyMode $scalePercent\n")
    }

    fun stop() {
        running = false
        connected = false
        sendQueue.offer("")
        try { clientSocket?.close() } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        clientSocket = null
        serverSocket = null
        writerThread = null
    }
}
