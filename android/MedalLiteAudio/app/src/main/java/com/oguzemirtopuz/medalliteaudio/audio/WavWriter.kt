package com.oguzemirtopuz.medalliteaudio.audio

import java.io.OutputStream

/**
 * 16-bit PCM verisini standart RIFF/WAVE (.wav) başlığı ile sıfır gecikmede yazar.
 */
object WavWriter {
    const val HEADER_SIZE = 44

    /**
     * Standart 44 baytlık WAV başlığını oluşturur.
     */
    fun buildHeader(
        pcmDataSize: Int,
        sampleRate: Int,
        channels: Int = 1,
        bitsPerSample: Int = 16
    ): ByteArray {
        val byteRate = sampleRate * channels * (bitsPerSample / 8)
        val blockAlign = (channels * (bitsPerSample / 8)).toShort()
        val totalDataLen = pcmDataSize + 36

        val h = ByteArray(HEADER_SIZE)
        // "RIFF"
        h[0] = 'R'.code.toByte()
        h[1] = 'I'.code.toByte()
        h[2] = 'F'.code.toByte()
        h[3] = 'F'.code.toByte()
        writeIntLE(h, 4, totalDataLen)
        // "WAVE"
        h[8] = 'W'.code.toByte()
        h[9] = 'A'.code.toByte()
        h[10] = 'V'.code.toByte()
        h[11] = 'E'.code.toByte()
        // "fmt "
        h[12] = 'f'.code.toByte()
        h[13] = 'm'.code.toByte()
        h[14] = 't'.code.toByte()
        h[15] = ' '.code.toByte()
        writeIntLE(h, 16, 16) // PCM chunk size
        writeShortLE(h, 20, 1) // AudioFormat = 1 (PCM)
        writeShortLE(h, 22, channels.toShort())
        writeIntLE(h, 24, sampleRate)
        writeIntLE(h, 28, byteRate)
        writeShortLE(h, 32, blockAlign)
        writeShortLE(h, 34, bitsPerSample.toShort())
        // "data"
        h[36] = 'd'.code.toByte()
        h[37] = 'a'.code.toByte()
        h[38] = 't'.code.toByte()
        h[39] = 'a'.code.toByte()
        writeIntLE(h, 40, pcmDataSize)
        return h
    }

    /**
     * Başlık + ham PCM verisini hedef OutputStream'e yazar.
     */
    fun write(
        pcmData: ByteArray,
        sampleRate: Int,
        output: OutputStream,
        channels: Int = 1,
        bitsPerSample: Int = 16
    ) {
        val header = buildHeader(pcmData.size, sampleRate, channels, bitsPerSample)
        output.write(header)
        output.write(pcmData)
        output.flush()
    }

    private fun writeIntLE(buf: ByteArray, offset: Int, value: Int) {
        buf[offset] = (value and 0xFF).toByte()
        buf[offset + 1] = ((value shr 8) and 0xFF).toByte()
        buf[offset + 2] = ((value shr 16) and 0xFF).toByte()
        buf[offset + 3] = ((value shr 24) and 0xFF).toByte()
    }

    private fun writeShortLE(buf: ByteArray, offset: Int, value: Short) {
        val v = value.toInt()
        buf[offset] = (v and 0xFF).toByte()
        buf[offset + 1] = ((v shr 8) and 0xFF).toByte()
    }
}
