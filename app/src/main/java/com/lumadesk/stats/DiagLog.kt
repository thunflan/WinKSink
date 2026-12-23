package com.lumadesk.stats

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

data class PipelineDiag(
    val tcpConnected: Boolean = false,
    val streamConfigOk: Boolean = false,
    val spsPpsOk: Boolean = false,
    val keyframeOk: Boolean = false,
    val decoderOk: Boolean = false,
    val tcpFrames: Long = 0L,
    val udpPackets: Long = 0L,
    val udpFrames: Long = 0L,
    val decodedFrames: Long = 0L,
    val decoderName: String = "—",
    val lastError: String = ""
)

/**
 * Logger leve e checklist de troubleshoot em tempo real para o app Android.
 * Permite identificar em 1 segundo em qual etapa uma conexão travou (TCP, Config, SPS/PPS, IDR, UDP ou MediaCodec).
 */
object DiagLog {
    private const val MAX_LINES = 60
    private val lock = Any()
    private val ring = ArrayDeque<String>(MAX_LINES + 1)

    private val _lines = MutableStateFlow<List<String>>(emptyList())
    val lines: StateFlow<List<String>> = _lines.asStateFlow()

    private val _pipeline = MutableStateFlow(PipelineDiag())
    val pipeline: StateFlow<PipelineDiag> = _pipeline.asStateFlow()

    @Volatile private var lastUdpCounterPublishMs = 0L
    @Volatile private var decodedCounter = 0L

    fun log(tag: String, msg: String) {
        val ts = SimpleDateFormat("HH:mm:ss", Locale.US).format(Date())
        val line = "[$ts][$tag] $msg"
        synchronized(lock) {
            ring.addLast(line)
            while (ring.size > MAX_LINES) ring.removeFirst()
            _lines.value = ring.toList()
        }
    }

    fun error(tag: String, msg: String) {
        log(tag, "ERRO: $msg")
        _pipeline.update { it.copy(lastError = "$tag: $msg") }
    }

    fun resetSession() {
        decodedCounter = 0L
        _pipeline.value = PipelineDiag()
    }

    fun onTcpConnected(host: String) {
        decodedCounter = 0L
        _pipeline.value = PipelineDiag(tcpConnected = true)
        log("TCP", "Windows conectado: $host")
    }

    fun onTcpDisconnected(reason: String) {
        _pipeline.update { it.copy(tcpConnected = false) }
        log("TCP", "Desconectado: $reason")
    }

    fun onStreamConfig(summary: String) {
        _pipeline.update { it.copy(streamConfigOk = true) }
        log("CFG", "StreamConfig: $summary")
    }

    fun onSpsPps(bytes: Int) {
        val first = !_pipeline.value.spsPpsOk
        _pipeline.update { it.copy(spsPpsOk = true) }
        if (first) log("CFG", "SPS/PPS recebido ($bytes B)")
    }

    fun onTcpVideoFrame(isKeyframe: Boolean) {
        val firstKey = isKeyframe && !_pipeline.value.keyframeOk
        _pipeline.update {
            it.copy(
                tcpFrames = it.tcpFrames + 1,
                keyframeOk = it.keyframeOk || isKeyframe
            )
        }
        if (firstKey) log("VID", "Primeiro Keyframe IDR recebido (TCP)")
    }

    fun onUdpPacket() {
        val now = System.currentTimeMillis()
        val cur = _pipeline.value
        if (cur.udpPackets == 0L || now - lastUdpCounterPublishMs >= 300L) {
            lastUdpCounterPublishMs = now
            _pipeline.update { it.copy(udpPackets = it.udpPackets + 1) }
        }
    }

    fun onUdpFrame(isKeyframe: Boolean) {
        val firstKey = isKeyframe && !_pipeline.value.keyframeOk
        _pipeline.update {
            it.copy(
                udpFrames = it.udpFrames + 1,
                keyframeOk = it.keyframeOk || isKeyframe
            )
        }
        if (firstKey) log("UDP", "Primeiro Keyframe IDR recebido (UDP)")
    }

    fun onDecoderStarted(name: String) {
        _pipeline.update { it.copy(decoderOk = true, decoderName = name) }
        log("DEC", "MediaCodec ativo: $name")
    }

    fun onFrameDecoded() {
        val count = ++decodedCounter
        if (count == 1L) {
            log("DEC", "Primeiro quadro decodificado e exibido na tela!")
        }
        if (count <= 5L || count % 60L == 0L) {
            _pipeline.update { it.copy(decodedFrames = count) }
        }
    }

    fun exportReport(): String {
        val p = _pipeline.value
        val header = buildString {
            appendLine("=== LumaDesk Android Diagnóstico ===")
            appendLine("TCP=${p.tcpConnected} | StreamCfg=${p.streamConfigOk} | SPS/PPS=${p.spsPpsOk} | Keyframe=${p.keyframeOk} | Decoder=${p.decoderOk} (${p.decoderName})")
            appendLine("TCPFrames=${p.tcpFrames} | UDPPkts=${p.udpPackets} | UDPFrames=${p.udpFrames} | Decoded=${p.decodedFrames}")
            if (p.lastError.isNotEmpty()) appendLine("LastError=${p.lastError}")
            appendLine("--- Últimos eventos ---")
        }
        return header + _lines.value.joinToString("\n")
    }
}
