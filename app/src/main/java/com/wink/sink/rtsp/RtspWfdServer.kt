package com.wink.sink.rtsp

import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger

/**
 * Servidor RTSP/WFD mínimo para handshake Miracast (M1–M7, keepalive M16 e IDR M13).
 *
 * A lógica de sessão está isolada para validar primeiro a conexão TCP :7236 na Fase 0
 * e depois acionar o pipeline RTP/MPEG-TS -> MediaCodec sem camadas de player.
 */
class RtspWfdServer(
    private val rtspPort: Int = DEFAULT_RTSP_PORT,
    private val rtpPort: Int = DEFAULT_RTP_PORT,
    private val audioEnabledProvider: () -> Boolean,
    private val onSourceConnected: (sourceHost: String) -> Unit,
    private val onPlayStarted: (sessionId: String) -> Unit,
    private val onSessionClosed: (reason: String) -> Unit
) {
    companion object {
        const val TAG = "RtspWfdServer"
        const val DEFAULT_RTSP_PORT = 7236
        const val DEFAULT_RTP_PORT = 1028
    }

    private var serverSocket: ServerSocket? = null
    private var clientSocket: Socket? = null
    private var writer: BufferedWriter? = null
    private val cseqCounter = AtomicInteger(100)
    @Volatile private var running = false
    @Volatile private var currentSessionId = "WINK_SINK_1"

    suspend fun start() = withContext(Dispatchers.IO) {
        if (running) return@withContext
        running = true

        try {
            val server = ServerSocket().apply {
                reuseAddress = true
                bind(InetSocketAddress(rtspPort))
            }
            serverSocket = server
            Log.i(TAG, "Aguardando Windows (Win+K) em RTSP :$rtspPort ...")

            while (running) {
                val socket = server.accept()
                socket.tcpNoDelay = true
                clientSocket = socket
                val host = socket.inetAddress?.hostAddress ?: "unknown"
                Log.i(TAG, "Conexão RTSP recebida de $host")
                onSourceConnected(host)

                handleClient(socket)
            }
        } catch (e: Exception) {
            if (running) {
                Log.e(TAG, "Erro no servidor RTSP: ${e.message}", e)
                onSessionClosed("Erro RTSP: ${e.message}")
            }
        } finally {
            stop()
        }
    }

    private fun handleClient(socket: Socket) {
        val reader = BufferedReader(InputStreamReader(socket.getInputStream()))
        val out = BufferedWriter(OutputStreamWriter(socket.getOutputStream()))
        writer = out

        try {
            while (running && !socket.isClosed) {
                val requestLine = reader.readLine() ?: break
                if (requestLine.isBlank()) continue

                val headers = mutableMapOf<String, String>()
                var line: String?
                while (reader.readLine().also { line = it } != null && line!!.isNotEmpty()) {
                    val idx = line!!.indexOf(':')
                    if (idx > 0) {
                        headers[line!!.substring(0, idx).trim().lowercase()] =
                            line!!.substring(idx + 1).trim()
                    }
                }

                val contentLength = headers["content-length"]?.toIntOrNull() ?: 0
                val body = if (contentLength > 0) {
                    val buf = CharArray(contentLength)
                    var read = 0
                    while (read < contentLength) {
                        val n = reader.read(buf, read, contentLength - read)
                        if (n <= 0) break
                        read += n
                    }
                    String(buf, 0, read)
                } else {
                    ""
                }

                val cseq = headers["cseq"] ?: "1"
                processRtspMessage(requestLine, cseq, headers, body, out)
            }
        } catch (e: Exception) {
            Log.w(TAG, "Sessão RTSP encerrada: ${e.message}")
        } finally {
            onSessionClosed("Conexão RTSP encerrada")
            try { socket.close() } catch (_: Exception) {}
            writer = null
            clientSocket = null
        }
    }

    private fun processRtspMessage(
        requestLine: String,
        cseq: String,
        headers: Map<String, String>,
        body: String,
        out: BufferedWriter
    ) {
        Log.d(TAG, "RX: $requestLine | CSeq=$cseq")
        when {
            requestLine.startsWith("OPTIONS ") -> {
                sendResponse(
                    out, cseq,
                    extraHeaders = mapOf(
                        "Public" to "org.wfa.wfd1.0, GET_PARAMETER, SET_PARAMETER, SETUP, PLAY, TEARDOWN"
                    )
                )
            }
            requestLine.startsWith("GET_PARAMETER ") -> {
                val params = body.lines().map { it.trim() }.filter { it.isNotEmpty() }
                val responseBody = WfdCapabilities.buildGetParameterResponse(
                    requestedParams = params,
                    rtpPort = rtpPort,
                    audioEnabled = audioEnabledProvider()
                )
                sendResponse(
                    out, cseq,
                    contentType = if (responseBody.isNotEmpty()) "text/parameters" else null,
                    body = responseBody
                )
            }
            requestLine.startsWith("SET_PARAMETER ") -> {
                sendResponse(out, cseq)
                if (body.contains("wfd_trigger_method: SETUP")) {
                    sendSetupRequest(out)
                }
            }
            requestLine.startsWith("RTSP/1.0 200") -> {
                headers["session"]?.let { currentSessionId = it.substringBefore(";").trim() }
                if (body.isEmpty() && headers.containsKey("session")) {
                    Log.i(TAG, "SETUP/PLAY confirmado pelo Windows (Session=$currentSessionId)")
                }
            }
            requestLine.startsWith("TEARDOWN ") -> {
                sendResponse(out, cseq)
                clientSocket?.close()
            }
            else -> sendResponse(out, cseq)
        }
    }

    private fun sendSetupRequest(out: BufferedWriter) {
        val cseq = cseqCounter.getAndIncrement()
        val req = buildString {
            append("SETUP rtsp://localhost/wfd1.0/streamid=0 RTSP/1.0\r\n")
            append("CSeq: $cseq\r\n")
            append("Transport: RTP/AVP/UDP;unicast;client_port=$rtpPort\r\n\r\n")
        }
        synchronized(out) {
            out.write(req)
            out.flush()
        }
        onPlayStarted(currentSessionId)
    }

    /**
     * Solicita um frame-chave IDR imediato (M13) quando houver perda severa de pacotes RTP.
     */
    fun requestIdrFrame() {
        val out = writer ?: return
        val body = "wfd_idr_request\r\n"
        val cseq = cseqCounter.getAndIncrement()
        val req = buildString {
            append("SET_PARAMETER rtsp://localhost/wfd1.0 RTSP/1.0\r\n")
            append("CSeq: $cseq\r\n")
            append("Session: $currentSessionId\r\n")
            append("Content-Type: text/parameters\r\n")
            append("Content-Length: ${body.length}\r\n\r\n")
            append(body)
        }
        try {
            synchronized(out) {
                out.write(req)
                out.flush()
            }
        } catch (e: Exception) {
            Log.w(TAG, "Falha ao enviar wfd_idr_request: ${e.message}")
        }
    }

    private fun sendResponse(
        out: BufferedWriter,
        cseq: String,
        contentType: String? = null,
        extraHeaders: Map<String, String> = emptyMap(),
        body: String = ""
    ) {
        val res = buildString {
            append("RTSP/1.0 200 OK\r\n")
            append("CSeq: $cseq\r\n")
            extraHeaders.forEach { (k, v) -> append("$k: $v\r\n") }
            if (contentType != null) append("Content-Type: $contentType\r\n")
            if (body.isNotEmpty()) append("Content-Length: ${body.toByteArray().size}\r\n")
            append("\r\n")
            append(body)
        }
        synchronized(out) {
            out.write(res)
            out.flush()
        }
    }

    fun stop() {
        running = false
        try { clientSocket?.close() } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        clientSocket = null
        serverSocket = null
        writer = null
    }
}
