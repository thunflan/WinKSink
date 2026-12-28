package com.lumadesk.protocol

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException

/**
 * Protocolo binário LumaFrame v1 (TCP :9000, Big-Endian).
 *
 * Cabeçalho fixo de 16 bytes:
 * - 0..1  (UInt16 BE): Magic 0x4C4D ('L', 'M')
 * - 2     (UInt8)    : tipo do pacote (0x01..0x05)
 * - 3     (UInt8)    : flags (bit0=KEYFRAME, bit1=HEVC)
 * - 4..7  (Int32 BE) : payloadLength (0..8_388_608)
 * - 8..15 (Int64 BE) : ptsUs (microssegundos monotônicos)
 */
object LumaFrameProtocol {
    const val MAGIC: Int = 0x4C4D
    const val HEADER_SIZE: Int = 16
    const val MAX_PAYLOAD_BYTES: Int = 8 * 1024 * 1024

    const val TYPE_STREAM_CONFIG: Byte = 0x01
    const val TYPE_VIDEO_CONFIG: Byte = 0x02
    const val TYPE_VIDEO_FRAME: Byte = 0x03
    const val TYPE_AUDIO_PCM: Byte = 0x04
    const val TYPE_HEARTBEAT: Byte = 0x05
    const val TYPE_AUTH: Byte = 0x09

    const val FLAG_KEYFRAME: Int = 0x01
    const val FLAG_HEVC: Int = 0x02

    // Padrão de portas estilo Sunshine (faixa alta sem conflito com 9000-9003)
    const val DEFAULT_MEDIA_PORT: Int = 47989
    const val DEFAULT_CONTROL_PORT: Int = 47999
    const val DEFAULT_DISCOVERY_PORT: Int = 47997

    const val DISCOVER_REQUEST: String = "LUMADESK_DISCOVER_V1"
    const val DISCOVER_RESPONSE_PREFIX: String = "LUMADESK_HERE_V1"

    data class StreamConfig(
        val codec: String,
        val width: Int,
        val height: Int,
        val fps: Int,
        val audioRate: Int = 48_000,
        val audioChannels: Int = 2
    ) {
        val isHevc: Boolean get() = codec.equals("hevc", ignoreCase = true) || codec.equals("h265", ignoreCase = true)

        fun format(): String = "$codec|$width|$height|$fps|$audioRate|$audioChannels"

        companion object {
            fun parse(raw: String): StreamConfig? {
                val parts = raw.trim().split('|')
                if (parts.size < 6) return null
                val codec = parts[0].lowercase()
                if (codec != "h264" && codec != "hevc") return null
                val w = parts[1].toIntOrNull()?.takeIf { it > 0 } ?: return null
                val h = parts[2].toIntOrNull()?.takeIf { it > 0 } ?: return null
                val fps = parts[3].toIntOrNull()?.takeIf { it > 0 } ?: return null
                val rate = parts[4].toIntOrNull()?.takeIf { it > 0 } ?: 48_000
                val ch = parts[5].toIntOrNull()?.takeIf { it in 1..2 } ?: 2
                return StreamConfig(codec, w, h, fps, rate, ch)
            }
        }
    }

    class LumaPacket(
        val type: Byte,
        val flags: Int,
        val length: Int,
        val ptsUs: Long,
        val data: ByteArray
    ) {
        val isKeyframe: Boolean get() = (flags and FLAG_KEYFRAME) != 0
        val isHevc: Boolean get() = (flags and FLAG_HEVC) != 0
    }

    fun writeHeader(
        out: DataOutputStream,
        type: Byte,
        flags: Int,
        payloadLength: Int,
        ptsUs: Long
    ) {
        require(payloadLength in 0..MAX_PAYLOAD_BYTES) { "Payload inválido: $payloadLength" }
        out.writeShort(MAGIC)
        out.writeByte(type.toInt() and 0xFF)
        out.writeByte(flags and 0xFF)
        out.writeInt(payloadLength)
        out.writeLong(ptsUs)
    }

    /**
     * Lê um pacote completo do stream TCP. Retorna null em EOF limpo.
     * Lança IllegalStateException se o magic ou tamanho for inválido.
     * Reutiliza [reusableBuffer] quando couber; caso contrário aloca um array do tamanho exato.
     */
    fun readFrame(input: DataInputStream, reusableBuffer: ByteArray): LumaPacket? {
        val magic = try {
            input.readUnsignedShort()
        } catch (_: EOFException) {
            return null
        }
        if (magic != MAGIC) {
            throw IllegalStateException("Magic inválido: 0x${magic.toString(16)}")
        }
        val type = input.readByte()
        val flags = input.readUnsignedByte()
        val length = input.readInt()
        val ptsUs = input.readLong()
        if (length < 0 || length > MAX_PAYLOAD_BYTES) {
            throw IllegalStateException("Tamanho de payload fora do limite: $length")
        }
        val target = if (length == 0) {
            EMPTY_BYTES
        } else if (length <= reusableBuffer.size) {
            reusableBuffer
        } else {
            ByteArray(length)
        }
        if (length > 0) {
            input.readFully(target, 0, length)
        }
        return LumaPacket(type = type, flags = flags, length = length, ptsUs = ptsUs, data = target)
    }

    private val EMPTY_BYTES = ByteArray(0)
}
