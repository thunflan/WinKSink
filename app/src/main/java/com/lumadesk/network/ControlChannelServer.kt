package com.lumadesk.network

import android.util.Log
import com.lumadesk.protocol.LumaFrameProtocol
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.BufferedOutputStream
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Locale
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

data class SyncSettings(
    val fps: Int,
    val bitrate: String,
    val latencyMode: Int,
    val scalePercent: Int,
    val codec: String,
    val audioEnabled: Boolean,
    val autoTouchKeyboard: Boolean = false
)

/**
 * Canal TCP :47999 bidirecional de controle e entrada (Android <-> Windows).
 *
 * Envia mouse, touchpad, multi-touch (PT_TOUCH), stylus Windows Ink (PT_PEN),
 * teclado físico + Unicode ABNT2, OSK (teclado na tela do Windows), CFG, AUD, IDR e PING.
 * Recebe SYNC (mantém o HUD sincronizado com o Windows), PONG (mede RTT)
 * e responde sondas leves WHOIS (descoberta automática de IP via TCP quando UDP é bloqueado).
 */
class ControlChannelServer(
    private val port: Int = LumaFrameProtocol.DEFAULT_CONTROL_PORT,
    private val onSyncReceived: (SyncSettings) -> Unit = {},
    private val onRttMeasured: (Int) -> Unit = {},
    private val whoisInfoProvider: () -> String = { "LUMADESK_WHOIS_OK|Android|${LumaFrameProtocol.DEFAULT_MEDIA_PORT}|1920x1080|1" }
) {
    companion object {
        const val TAG = "LumaControlServer"
        private const val QUEUE_CAPACITY = 1024
        private val POISON_PILL = ""
    }

    @Volatile private var running = false
    @Volatile private var connected = false
    private var serverSocket: ServerSocket? = null
    private var clientSocket: Socket? = null
    private val sessionLock = Any()
    private val sendQueue = LinkedBlockingQueue<String>(QUEUE_CAPACITY)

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
            Log.i(TAG, "ControlChannelServer ouvindo em TCP :$port")

            while (running) {
                val sock = server.accept()
                sock.tcpNoDelay = true
                Thread({
                    handleAcceptedSocket(sock)
                }, "LumaControlAccept").apply {
                    isDaemon = true
                    start()
                }
            }
        } catch (e: Exception) {
            if (running) Log.e(TAG, "Erro ControlChannelServer: ${e.message}", e)
        } finally {
            stop()
        }
    }

    private fun handleAcceptedSocket(sock: Socket) {
        try {
            val reader = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
            // Verifica rapidamente se é uma sonda de descoberta TCP (WHOIS) sem derrubar sessão ativa
            sock.soTimeout = 450
            val firstRaw: String? = try {
                reader.readLine()
            } catch (_: java.net.SocketTimeoutException) {
                null
            }
            sock.soTimeout = 0

            val firstLine = firstRaw?.trimStart('\uFEFF')?.trim()
            if (firstLine == "WHOIS") {
                try {
                    val reply = whoisInfoProvider().trim() + "\n"
                    val out = sock.getOutputStream()
                    out.write(reply.toByteArray(Charsets.UTF_8))
                    out.flush()
                } catch (_: Exception) {}
                try { sock.close() } catch (_: Exception) {}
                return
            }

            // Conexão real de controle: substitui eventual sessão anterior
            synchronized(sessionLock) {
                val prev = clientSocket
                if (prev != null && prev !== sock) {
                    try { prev.close() } catch (_: Exception) {}
                }
                clientSocket = sock
                connected = true
                sendQueue.clear()
            }
            Log.i(TAG, "Controle conectado: ${sock.inetAddress?.hostAddress}")

            if (!firstLine.isNullOrEmpty()) {
                processControlLine(firstLine)
            }

            val readerThread = Thread({
                readLoop(sock, reader)
            }, "LumaControlReader").apply {
                isDaemon = true
                start()
            }

            val pingThread = Thread({
                pingLoop(sock)
            }, "LumaControlPing").apply {
                isDaemon = true
                start()
            }

            val out = BufferedOutputStream(sock.getOutputStream(), 2048)
            try {
                clientLoop@ while (running && !sock.isClosed && clientSocket === sock) {
                    val msg = sendQueue.poll(1000, TimeUnit.MILLISECONDS) ?: continue
                    if (msg === POISON_PILL || msg.isEmpty()) break
                    out.write(msg.toByteArray(Charsets.UTF_8))
                    while (true) {
                        val next = sendQueue.poll() ?: break
                        if (next === POISON_PILL || next.isEmpty()) {
                            out.flush()
                            break@clientLoop
                        }
                        out.write(next.toByteArray(Charsets.UTF_8))
                    }
                    out.flush()
                }
            } catch (e: Exception) {
                Log.w(TAG, "Canal de controle encerrado: ${e.message}")
            } finally {
                synchronized(sessionLock) {
                    if (clientSocket === sock) {
                        connected = false
                        clientSocket = null
                    }
                }
                try { sock.close() } catch (_: Exception) {}
                try { readerThread.interrupt() } catch (_: Exception) {}
                try { pingThread.interrupt() } catch (_: Exception) {}
            }
        } catch (_: Exception) {
            try { sock.close() } catch (_: Exception) {}
        }
    }

    private fun readLoop(sock: Socket, reader: BufferedReader) {
        try {
            while (running && !sock.isClosed) {
                val rawLine = reader.readLine() ?: break
                val line = rawLine.trimStart('\uFEFF').trim()
                if (line.isEmpty()) continue
                processControlLine(line)
            }
        } catch (_: Exception) {}
    }

    private fun processControlLine(line: String) {
        val parts = line.split(' ', '\t').filter { it.isNotEmpty() }
        if (parts.isEmpty()) return
        when (parts[0]) {
            "PONG" -> if (parts.size >= 2) {
                val sentMs = parts[1].toLongOrNull() ?: return
                val rtt = (System.currentTimeMillis() - sentMs).toInt().coerceIn(0, 9999)
                onRttMeasured(rtt)
            }
            "SYNC" -> if (parts.size >= 7) {
                val fps = parts[1].toIntOrNull() ?: return
                val bitrate = parts[2]
                val lat = parts[3].toIntOrNull() ?: return
                val scale = parts[4].toIntOrNull() ?: return
                val codec = parts[5].lowercase()
                val audioOn = parts[6] == "1"
                val autoTouchKb = parts.getOrNull(7) == "1"
                onSyncReceived(SyncSettings(fps, bitrate, lat, scale, codec, audioOn, autoTouchKb))
            }
        }
    }

    private fun pingLoop(sock: Socket) {
        try {
            while (running && connected && !sock.isClosed && clientSocket === sock) {
                Thread.sleep(2000)
                if (connected && clientSocket === sock) {
                    enqueue("PING ${System.currentTimeMillis()}\n", critical = false)
                }
            }
        } catch (_: InterruptedException) {}
    }

    private fun enqueue(line: String, critical: Boolean) {
        if (!connected) return
        if (sendQueue.offer(line)) return

        if (critical) {
            // Tenta liberar espaço descartando um movimento antigo se a fila encher
            sendQueue.poll()
            sendQueue.offer(line)
        }
        // Movimentos não críticos excedentes são descartados silenciosamente para zero atraso
    }

    fun sendMouseMove(normX: Float, normY: Float) {
        val x = normX.coerceIn(0f, 1f)
        val y = normY.coerceIn(0f, 1f)
        enqueue(String.format(Locale.US, "MM %.4f %.4f\n", x, y), critical = false)
    }

    fun sendMouseRelative(dxPx: Float, dyPx: Float) {
        if (dxPx == 0f && dyPx == 0f) return
        enqueue(String.format(Locale.US, "MR %.2f %.2f\n", dxPx, dyPx), critical = false)
    }

    fun sendMouseDown(button: Int) = enqueue("MD $button\n", critical = true)
    fun sendMouseUp(button: Int) = enqueue("MU $button\n", critical = true)

    fun sendMouseWheel(vDelta: Float, hDelta: Float = 0f) {
        if (vDelta == 0f && hDelta == 0f) return
        enqueue(String.format(Locale.US, "MW %.3f %.3f\n", vDelta, hDelta), critical = false)
    }

    fun sendTouch(action: Char, slotId: Int, normX: Float, normY: Float) {
        val critical = action == 'D' || action == 'U' || action == 'C'
        val x = normX.coerceIn(0f, 1f)
        val y = normY.coerceIn(0f, 1f)
        enqueue(String.format(Locale.US, "TCH %c %d %.4f %.4f\n", action, slotId.coerceIn(0, 9), x, y), critical)
    }

    fun sendPen(
        action: Char,
        normX: Float,
        normY: Float,
        pressure: Float,
        tiltX: Int,
        tiltY: Int,
        flags: Int
    ) {
        val critical = action == 'D' || action == 'U' || action == 'X'
        val x = normX.coerceIn(0f, 1f)
        val y = normY.coerceIn(0f, 1f)
        val p = pressure.coerceIn(0f, 1f)
        enqueue(
            String.format(
                Locale.US,
                "PEN %c %.4f %.4f %.3f %d %d %d\n",
                action, x, y, p, tiltX.coerceIn(-90, 90), tiltY.coerceIn(-90, 90), flags
            ),
            critical
        )
    }

    fun sendKeyDown(vkCode: Int) {
        if (vkCode in 1..254) enqueue("KD $vkCode\n", critical = true)
    }

    fun sendKeyUp(vkCode: Int) {
        if (vkCode in 1..254) enqueue("KU $vkCode\n", critical = true)
    }

    fun sendUnicode(codePoint: Int) {
        if (codePoint > 0) enqueue("TXT $codePoint\n", critical = true)
    }

    fun sendReleaseAll() = enqueue("REL\n", critical = true)

    fun sendConfig(fps: Int, bitrate: String, latencyMode: Int, scalePercent: Int, codec: String) {
        enqueue("CFG $fps $bitrate $latencyMode $scalePercent ${codec.lowercase()}\n", critical = true)
    }

    fun sendAudioToggle(enabled: Boolean) {
        enqueue("AUD ${if (enabled) 1 else 0}\n", critical = true)
    }

    fun sendAutoTouchKeyboard(enabled: Boolean) {
        enqueue("OSK ${if (enabled) 1 else 0}\n", critical = true)
    }

    fun sendToggleWindowsKeyboard() {
        enqueue("OSK toggle\n", critical = true)
    }

    fun sendIdrRequest() {
        enqueue("IDR\n", critical = true)
    }

    fun sendUdpOk() {
        enqueue("UDPOK\n", critical = true)
    }

    fun stop() {
        running = false
        connected = false
        sendQueue.offer(POISON_PILL)
        try { clientSocket?.close() } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        clientSocket = null
        serverSocket = null
    }
}
