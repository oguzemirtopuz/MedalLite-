package com.oguzemirtopuz.medalliteaudio.audio

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.media.MediaMuxer
import java.io.File

/**
 * Ham 16-bit mono PCM verisini Android'in yerleşik MediaCodec (AAC-LC) + MediaMuxer
 * bileşenleriyle kompakt .m4a dosyasına dönüştürür.
 */
object M4aEncoder {
    private const val TIMEOUT_US = 10_000L

    fun encodePcmToM4a(
        pcmData: ByteArray,
        sampleRate: Int,
        bitrate: Int,
        outputFile: File,
        channels: Int = 1
    ) {
        require(pcmData.isNotEmpty()) { "Boş ses verisi kodlanamaz." }

        val format = MediaFormat.createAudioFormat(MediaFormat.MIMETYPE_AUDIO_AAC, sampleRate, channels).apply {
            setInteger(MediaFormat.KEY_AAC_PROFILE, MediaCodecInfo.CodecProfileLevel.AACObjectLC)
            setInteger(MediaFormat.KEY_BIT_RATE, bitrate)
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, 16 * 1024)
        }

        val codec = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_AUDIO_AAC)
        val muxer = MediaMuxer(outputFile.absolutePath, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4)
        val bufferInfo = MediaCodec.BufferInfo()
        val bytesPerFrame = channels * 2

        var muxerStarted = false
        var trackIndex = -1
        var inputDone = false
        var outputDone = false
        var offset = 0
        var totalFramesRead = 0L

        try {
            codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            codec.start()

            while (!outputDone) {
                if (!inputDone) {
                    val inIndex = codec.dequeueInputBuffer(TIMEOUT_US)
                    if (inIndex >= 0) {
                        val inBuf = codec.getInputBuffer(inIndex)!!
                        inBuf.clear()

                        val remaining = pcmData.size - offset
                        if (remaining <= 0) {
                            val eosPtsUs = (totalFramesRead * 1_000_000L) / sampleRate
                            codec.queueInputBuffer(
                                inIndex, 0, 0, eosPtsUs, MediaCodec.BUFFER_FLAG_END_OF_STREAM
                            )
                            inputDone = true
                        } else {
                            val chunkSize = minOf(remaining, inBuf.capacity())
                            val alignedSize = chunkSize - (chunkSize % bytesPerFrame)
                            val sizeToCopy = if (alignedSize > 0) alignedSize else remaining
                            inBuf.put(pcmData, offset, sizeToCopy)

                            val ptsUs = (totalFramesRead * 1_000_000L) / sampleRate
                            codec.queueInputBuffer(inIndex, 0, sizeToCopy, ptsUs, 0)
                            offset += sizeToCopy
                            totalFramesRead += (sizeToCopy / bytesPerFrame)
                        }
                    }
                }

                var outIndex = codec.dequeueOutputBuffer(bufferInfo, TIMEOUT_US)
                while (outIndex >= 0 || outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    if (outIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                        if (!muxerStarted) {
                            trackIndex = muxer.addTrack(codec.outputFormat)
                            muxer.start()
                            muxerStarted = true
                        }
                    } else if (outIndex >= 0) {
                        val encodedData = codec.getOutputBuffer(outIndex)!!
                        if ((bufferInfo.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0) {
                            bufferInfo.size = 0
                        }
                        if (bufferInfo.size > 0 && muxerStarted) {
                            encodedData.position(bufferInfo.offset)
                            encodedData.limit(bufferInfo.offset + bufferInfo.size)
                            muxer.writeSampleData(trackIndex, encodedData, bufferInfo)
                        }
                        codec.releaseOutputBuffer(outIndex, false)
                        if ((bufferInfo.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) {
                            outputDone = true
                            break
                        }
                    }
                    outIndex = codec.dequeueOutputBuffer(bufferInfo, 0)
                }
            }
        } finally {
            try { codec.stop() } catch (_: Exception) {}
            try { codec.release() } catch (_: Exception) {}
            if (muxerStarted) {
                try { muxer.stop() } catch (_: Exception) {}
            }
            try { muxer.release() } catch (_: Exception) {}
        }
    }
}
