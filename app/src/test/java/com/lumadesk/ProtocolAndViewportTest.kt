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
}
