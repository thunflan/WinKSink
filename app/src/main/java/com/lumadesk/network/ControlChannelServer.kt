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

sealed class PairOutcome {
    data class Ok(val sessionToken: String) : PairOutcome()
    data object BadPin : PairOutcome()
    data class Locked(val waitSeconds: Int) : PairOutcome()
}

/**
 * Canal TCP :47999 bidirecional de controle e entrada (Android <-> Windows).
 *
 * Segurança:
 * - Exige CHALLENGE -> AUTH (HMAC-SHA256 com segredo salvo) ou PAIR (PIN de 6 dígitos sem tráfego em texto puro).
 * - Nenhuma conexão não autenticada pode substituir a sessão ativa ou injetar comandos.
 * - Responde sondas leves WHOIS|<pcId>|<pcName> (descoberta bidirecional TCP quando UDP é bloqueado).
 */
class ControlChannelServer(
    private val port: Int = LumaFrameProtocol.DEFAULT_CONTROL_PORT,
    private val tabletId: String,
    private val onSyncReceived: (SyncSettings) -> Unit = {},
    private val onRttMeasured: (Int) -> Unit = {},
    private val whoisInfoProvider: () -> String = { "LUMADESK_WHOIS_OK|Android|${LumaFrameProtocol.DEFAULT_MEDIA_PORT}|1920x1080|1|$tabletId|" },
    private val onPcSeen: (pcId: String, pcName: String, ip: String) -> Unit = { _, _, _ -> },
    private val verifyAuth: (clientId: String, pcName: String, serverNonce: String, proofHex: String, peerIp: String) -> String?,
    private val verifyPair: (clientId: String, pcName: String, serverNonce: String, clientNonce: String, proofHex: String, remember: Boolean, peerIp: String) -> PairOutcome,
    private val onSessionClosed: (sessionToken: String) -> Unit = {}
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
        var sessionToken: String? = null
        try {
            val peerIp = sock.inetAddress?.hostAddress ?: ""
            val reader = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
            val rawOut = BufferedOutputStream(sock.getOutputStream(), 2048)

            // Verifica rapidamente se é uma sonda de descoberta TCP (WHOIS) sem tocar na sessão ativa
            sock.soTimeout = 350
            val probeRaw: String? = try {
                reader.readLine()
            } catch (_: java.net.SocketTimeoutException) {
                null
            }
            val probeLine = probeRaw?.trimStart('\uFEFF')?.trim()
            if (probeLine != null && (probeLine == "WHOIS" || probeLine.startsWith("WHOIS|"))) {
                val wParts = probeLine.split('|')
                if (wParts.size >= 3 && wParts[1].isNotBlank() && peerIp.isNotBlank()) {
                    onPcSeen(wParts[1].trim(), wParts[2].trim(), peerIp)
                }
                try {
                    val reply = whoisInfoProvider().trim() + "\n"
                    rawOut.write(reply.toByteArray(Charsets.UTF_8))
                    rawOut.flush()
                } catch (_: Exception) {}
                try { sock.close() } catch (_: Exception) {}
                return
            }

            // Fase obrigatória de autenticação CHALLENGE -> AUTH / PAIR (antes de substituir qualquer sessão ativa!)
            val serverNonce = com.lumadesk.security.LumaAuth.generateRandomHex(16)
            rawOut.write("CHALLENGE $tabletId $serverNonce\n".toByteArray(Charsets.UTF_8))
            rawOut.flush()

            sock.soTimeout = 90_000
            var pendingFirstLine: String? = if (!probeLine.isNullOrEmpty() &&
                !probeLine.startsWith("HELLO")
            ) probeLine else null

            authLoop@ while (running && !sock.isClosed && sessionToken == null) {
                val authLine = pendingFirstLine ?: (reader.readLine()?.trimStart('\uFEFF')?.trim() ?: break)
                pendingFirstLine = null
                if (authLine.isEmpty() || authLine.startsWith("HELLO")) continue

                val parts = authLine.split('|')
                when (parts[0]) {
                    "AUTH" -> {
                        // AUTH|<clientId>|<pcName>|<proofHex>
                        if (parts.size < 4) {
                            rawOut.write("AUTH_ERR BAD_FORMAT\n".toByteArray(Charsets.UTF_8))
                            rawOut.flush()
                            break@authLoop
                        }
                        val clientId = parts[1].trim()
                        val pcName = parts[2].trim()
                        val proofHex = parts[3].trim()
                        val tok = verifyAuth(clientId, pcName, serverNonce, proofHex, peerIp)
                        if (tok != null) {
                            sessionToken = tok
                            rawOut.write("AUTH_OK $tok\n".toByteArray(Charsets.UTF_8))
                            rawOut.flush()
                        } else {
                            // Dispositivo ainda não pareado (ou revogado): pede pareamento por PIN no mesmo socket
                            rawOut.write("AUTH_NEED_PIN\n".toByteArray(Charsets.UTF_8))
                            rawOut.flush()
                        }
                    }

                    "PAIR" -> {
                        // PAIR|<clientId>|<pcName>|<clientNonce>|<proofHex>|<remember:0|1>
                        if (parts.size < 6) {
                            rawOut.write("AUTH_ERR BAD_FORMAT\n".toByteArray(Charsets.UTF_8))
                            rawOut.flush()
                            break@authLoop
                        }
                        val clientId = parts[1].trim()
                        val pcName = parts[2].trim()
                        val clientNonce = parts[3].trim()
                        val proofHex = parts[4].trim()
                        val remember = parts[5].trim() == "1"
                        when (val outcome = verifyPair(clientId, pcName, serverNonce, clientNonce, proofHex, remember, peerIp)) {
                            is PairOutcome.Ok -> {
                                sessionToken = outcome.sessionToken
                                rawOut.write("AUTH_OK ${outcome.sessionToken}\n".toByteArray(Charsets.UTF_8))
                                rawOut.flush()
                            }
                            PairOutcome.BadPin -> {
                                rawOut.write("AUTH_ERR BAD_PIN\n".toByteArray(Charsets.UTF_8))
                                rawOut.flush()
                            }
                            is PairOutcome.Locked -> {
                                rawOut.write("AUTH_ERR LOCKED ${outcome.waitSeconds}\n".toByteArray(Charsets.UTF_8))
                                rawOut.flush()
                                break@authLoop
                            }
                        }
                    }

                    else -> {
                        rawOut.write("AUTH_NEED_PIN\n".toByteArray(Charsets.UTF_8))
                        rawOut.flush()
                    }
                }
            }

            val validToken = sessionToken
            if (validToken == null) {
                try { sock.close() } catch (_: Exception) {}
                return
            }

            sock.soTimeout = 0

            // Somente após autenticação bem-sucedida promove este socket como sessão ativa
            synchronized(sessionLock) {
                val prev = clientSocket
                if (prev != null && prev !== sock) {
                    try { prev.close() } catch (_: Exception) {}
                }
                clientSocket = sock
                connected = true
                sendQueue.clear()
            }
            Log.i(TAG, "Controle autenticado: $peerIp")
            com.lumadesk.stats.DiagLog.log("SEC", "Sessão autenticada: $peerIp")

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

            try {
                clientLoop@ while (running && !sock.isClosed && clientSocket === sock) {
                    val msg = sendQueue.poll(1000, TimeUnit.MILLISECONDS) ?: continue
                    if (msg === POISON_PILL || msg.isEmpty()) break
                    rawOut.write(msg.toByteArray(Charsets.UTF_8))
                    while (true) {
                        val next = sendQueue.poll() ?: break
                        if (next === POISON_PILL || next.isEmpty()) {
                            rawOut.flush()
                            break@clientLoop
                        }
                        rawOut.write(next.toByteArray(Charsets.UTF_8))
                    }
                    rawOut.flush()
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
                onSessionClosed(validToken)
                try { sock.close() } catch (_: Exception) {}
                try { readerThread.interrupt() } catch (_: Exception) {}
                try { pingThread.interrupt() } catch (_: Exception) {}
            }
        } catch (_: Exception) {
            sessionToken?.let { onSessionClosed(it) }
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
