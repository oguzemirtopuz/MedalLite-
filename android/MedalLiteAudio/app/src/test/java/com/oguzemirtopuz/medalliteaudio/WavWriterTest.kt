package com.oguzemirtopuz.medalliteaudio

import com.oguzemirtopuz.medalliteaudio.audio.WavWriter
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

class WavWriterTest {

    @Test
    fun buildHeaderWritesValidRiffWaveMetadata() {
        val pcmSize = 96_000
        val sampleRate = 48_000
        val header = WavWriter.buildHeader(
            pcmDataSize = pcmSize,
            sampleRate = sampleRate,
            channels = 1,
            bitsPerSample = 16
        )

        assertEquals(WavWriter.HEADER_SIZE, header.size)
        val bb = ByteBuffer.wrap(header).order(ByteOrder.LITTLE_ENDIAN)

        assertEquals("RIFF", String(header, 0, 4))
        assertEquals(pcmSize + 36, bb.getInt(4))
        assertEquals("WAVE", String(header, 8, 4))
        assertEquals("fmt ", String(header, 12, 4))
        assertEquals(16, bb.getInt(16)) // PCM fmt chunk boyutu
        assertEquals(1.toShort(), bb.getShort(20)) // PCM format
        assertEquals(1.toShort(), bb.getShort(22)) // Mono
        assertEquals(sampleRate, bb.getInt(24))
        assertEquals(sampleRate * 2, bb.getInt(28)) // ByteRate = 48000 * 1 * 2
        assertEquals(2.toShort(), bb.getShort(32)) // BlockAlign
        assertEquals(16.toShort(), bb.getShort(34)) // BitsPerSample
        assertEquals("data", String(header, 36, 4))
        assertEquals(pcmSize, bb.getInt(40))
    }

    @Test
    fun writeOutputsHeaderFollowedByPcmPayload() {
        val pcm = byteArrayOf(0x01, 0x02, 0x03, 0x04, 0x05, 0x06)
        val out = ByteArrayOutputStream()
        WavWriter.write(pcmData = pcm, sampleRate = 44_100, output = out)
        val bytes = out.toByteArray()

        assertEquals(WavWriter.HEADER_SIZE + pcm.size, bytes.size)
        val payload = bytes.copyOfRange(WavWriter.HEADER_SIZE, bytes.size)
        assertArrayEquals(pcm, payload)
    }
}
