package com.lumadesk

import com.lumadesk.input.StylusHelper
import com.lumadesk.protocol.LumaFrameProtocol
import com.lumadesk.protocol.ViewportMapper
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import kotlin.math.PI

class ProtocolAndViewportTest {

    @Test
    fun frameRoundTripAllTypes() {
        val baos = ByteArrayOutputStream()
        val dos = DataOutputStream(baos)

        val cfgPayload = "hevc|2560|1440|60|48000|2".toByteArray(Charsets.UTF_8)
        LumaFrameProtocol.writeHeader(dos, LumaFrameProtocol.TYPE_STREAM_CONFIG, LumaFrameProtocol.FLAG_HEVC, cfgPayload.size, 0L)
        dos.write(cfgPayload)

        val vCfg = byteArrayOf(0, 0, 0, 1, 0x67, 0x42, 0, 0, 0, 1, 0x68, 0xCE.toByte())
        LumaFrameProtocol.writeHeader(dos, LumaFrameProtocol.TYPE_VIDEO_CONFIG, 0, vCfg.size, 1234L)
        dos.write(vCfg)

        val frame = byteArrayOf(0, 0, 0, 1, 0x65, 0x88.toByte(), 0x11)
        LumaFrameProtocol.writeHeader(
            dos,
            LumaFrameProtocol.TYPE_VIDEO_FRAME,
            LumaFrameProtocol.FLAG_KEYFRAME or LumaFrameProtocol.FLAG_HEVC,
            frame.size,
            56789L
        )
        dos.write(frame)

        val pcm = byteArrayOf(1, 2, 3, 4)
        LumaFrameProtocol.writeHeader(dos, LumaFrameProtocol.TYPE_AUDIO_PCM, 0, pcm.size, 777L)
        dos.write(pcm)

        LumaFrameProtocol.writeHeader(dos, LumaFrameProtocol.TYPE_HEARTBEAT, 0, 0, 999L)
        dos.flush()

        val dis = DataInputStream(ByteArrayInputStream(baos.toByteArray()))
        val buf = ByteArray(1024)

        val p1 = LumaFrameProtocol.readFrame(dis, buf)
        assertNotNull(p1)
        assertEquals(LumaFrameProtocol.TYPE_STREAM_CONFIG, p1!!.type)
        assertTrue(p1.isHevc)
        val parsed = LumaFrameProtocol.StreamConfig.parse(String(p1.data, 0, p1.length))
        assertNotNull(parsed)
        assertEquals("hevc", parsed!!.codec)
        assertEquals(2560, parsed.width)
        assertEquals(1440, parsed.height)
        assertEquals(60, parsed.fps)

        val p2 = LumaFrameProtocol.readFrame(dis, buf)!!
        assertEquals(LumaFrameProtocol.TYPE_VIDEO_CONFIG, p2.type)
        assertArrayEquals(vCfg, p2.data.copyOf(p2.length))

        val p3 = LumaFrameProtocol.readFrame(dis, buf)!!
        assertEquals(LumaFrameProtocol.TYPE_VIDEO_FRAME, p3.type)
        assertTrue(p3.isKeyframe)
        assertTrue(p3.isHevc)
        assertEquals(56789L, p3.ptsUs)
        assertArrayEquals(frame, p3.data.copyOf(p3.length))

        val p4 = LumaFrameProtocol.readFrame(dis, buf)!!
        assertEquals(LumaFrameProtocol.TYPE_AUDIO_PCM, p4.type)
        assertEquals(4, p4.length)

        val p5 = LumaFrameProtocol.readFrame(dis, buf)!!
        assertEquals(LumaFrameProtocol.TYPE_HEARTBEAT, p5.type)
        assertEquals(0, p5.length)
        assertFalse(p5.isKeyframe)

        assertNull(LumaFrameProtocol.readFrame(dis, buf))
    }

    @Test(expected = IllegalStateException::class)
    fun rejectsInvalidMagic() {
        val baos = ByteArrayOutputStream()
        DataOutputStream(baos).apply {
            writeShort(0xDEAD)
            writeByte(1)
            writeByte(0)
            writeInt(0)
            writeLong(0)
        }
        LumaFrameProtocol.readFrame(DataInputStream(ByteArrayInputStream(baos.toByteArray())), ByteArray(64))
    }

    @Test(expected = IllegalStateException::class)
    fun rejectsOversizedPayload() {
        val baos = ByteArrayOutputStream()
        DataOutputStream(baos).apply {
            writeShort(LumaFrameProtocol.MAGIC)
            writeByte(3)
            writeByte(0)
            writeInt(LumaFrameProtocol.MAX_PAYLOAD_BYTES + 1)
            writeLong(0)
        }
        LumaFrameProtocol.readFrame(DataInputStream(ByteArrayInputStream(baos.toByteArray())), ByteArray(64))
    }

    @Test
    fun viewportMapperLetterboxAndFill() {
        // 1920x1080 (16:9) inside 2944x1840 (16:10)
        val letterbox = ViewportMapper.computeViewport(2944, 1840, 1920, 1080, fillScreen = false)
        assertEquals(2944, letterbox.widthPx)
        assertEquals(1656, letterbox.heightPx)

        val fill = ViewportMapper.computeViewport(2944, 1840, 1920, 1080, fillScreen = true)
        assertEquals(2944, fill.widthPx)
        assertEquals(1840, fill.heightPx)

        assertEquals(0f, ViewportMapper.normalizeCoord(-12f, 1000), 0.0001f)
        assertEquals(0.5f, ViewportMapper.normalizeCoord(500f, 1000), 0.0001f)
        assertEquals(1f, ViewportMapper.normalizeCoord(1200f, 1000), 0.0001f)
    }

    @Test
    fun stylusTiltConversion() {
        assertEquals(0 to 0, StylusHelper.computeTiltDegrees(0f, 0f))
        val (tx, ty) = StylusHelper.computeTiltDegrees((PI / 4.0).toFloat(), (PI / 2.0).toFloat())
        assertEquals(45, tx)
        assertEquals(0, ty)
    }

    private fun buildUdpPacket(
        frameId: Int,
        blockIndex: Int,
        shardIndex: Int,
        dataCount: Int,
        totalDataShards: Int,
        flags: Int,
        ptsMs: Int,
        payload: ByteArray
    ): ByteArray {
        val baos = ByteArrayOutputStream(com.lumadesk.protocol.LumaUdpReassembler.HEADER_SIZE + payload.size)
        DataOutputStream(baos).apply {
            writeShort(com.lumadesk.protocol.LumaUdpReassembler.MAGIC)
            writeInt(frameId)
            writeShort(blockIndex)
            writeByte(shardIndex)
            writeByte(dataCount)
            writeShort(totalDataShards)
            writeByte(flags)
            writeByte(0)
            writeShort(payload.size)
            writeInt(ptsMs)
            write(payload)
        }
        return baos.toByteArray()
    }

    @Test
    fun udpReassemblerRecoversLostShardWithXorFecAndEvictsStaleSlots() {
        val reassembler = com.lumadesk.protocol.LumaUdpReassembler()
        val shardSize = com.lumadesk.protocol.LumaUdpReassembler.MAX_SHARD_PAYLOAD
        // 10 shards: bloco 0 (8 shards) + bloco 1 (2 shards: 1360 + 400)
        val original = ByteArray(9 * shardSize + 400) { i -> ((i * 29 + 13) and 0xFF).toByte() }
        val flags = com.lumadesk.protocol.LumaUdpReassembler.FLAG_KEYFRAME or
            com.lumadesk.protocol.LumaUdpReassembler.FLAG_HEVC or
            com.lumadesk.protocol.LumaUdpReassembler.FLAG_HAS_FEC

        // Gera pacotes do bloco 0 (8 shards + 1 paridade) e simula perda do shard 2
        val parity0 = ByteArray(shardSize)
        var assembled: com.lumadesk.protocol.LumaUdpReassembler.AssembledFrame? = null
        for (i in 0 until 8) {
            val slice = original.copyOfRange(i * shardSize, (i + 1) * shardSize)
            for (b in 0 until shardSize) parity0[b] = (parity0[b].toInt() xor slice[b].toInt()).toByte()
            if (i == 2) continue // simula perda no Wi-Fi!
            val pkt = buildUdpPacket(10, 0, i, 8, 10, flags, 500, slice)
            assertNull(reassembler.onPacket(pkt, pkt.size))
        }
        // Envia paridade do bloco 0 -> recupera shard 2
        val parityPkt0 = buildUdpPacket(10, 0, 8, 8, 10, flags, 500, parity0)
        assertNull(reassembler.onPacket(parityPkt0, parityPkt0.size))

        // Envia bloco 1 (2 shards sem perda)
        val s8 = original.copyOfRange(8 * shardSize, 9 * shardSize)
        val s9 = original.copyOfRange(9 * shardSize, original.size)
        val pkt8 = buildUdpPacket(10, 1, 0, 2, 10, flags, 500, s8)
        val pkt9 = buildUdpPacket(10, 1, 1, 2, 10, flags, 500, s9)
        assertNull(reassembler.onPacket(pkt8, pkt8.size))
        assembled = reassembler.onPacket(pkt9, pkt9.size)

        assertNotNull(assembled)
        assertTrue(assembled!!.recoveredByFec)
        assertTrue(assembled.isKeyframe)
        assertTrue(assembled.isHevc)
        assertEquals(500_000L, assembled.ptsUs)
        assertArrayEquals(original, assembled.data)
        assertEquals(1L, reassembler.fecRecoveredFramesCount)
        assertEquals(0L, reassembler.droppedFramesCount)

        // Testa fila curta (max 2 slots): envia frames 11, 12 incompletos e 13 -> evicção do 11
        val dummy = byteArrayOf(1, 2, 3, 4)
        val p11 = buildUdpPacket(11, 0, 0, 2, 2, 0, 516, dummy)
        val p12 = buildUdpPacket(12, 0, 0, 2, 2, 0, 533, dummy)
        val p13 = buildUdpPacket(13, 0, 0, 2, 2, 0, 550, dummy)
        assertNull(reassembler.onPacket(p11, p11.size))
        assertNull(reassembler.onPacket(p12, p12.size))
        assertNull(reassembler.onPacket(p13, p13.size))
        assertEquals(1L, reassembler.droppedFramesCount)
    }
}
