package com.oguzemirtopuz.medalliteaudio

import com.oguzemirtopuz.medalliteaudio.audio.AudioRingBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class AudioRingBufferTest {

    @Test
    fun emptyBufferReturnsEmptySnapshot() {
        val ring = AudioRingBuffer(capacityBytes = 10)
        assertEquals(0, ring.availableBytes())
        assertEquals(0, ring.snapshotLast(10).size)
    }

    @Test
    fun partialWritePreservesChronologicalOrder() {
        val ring = AudioRingBuffer(capacityBytes = 10)
        val input = byteArrayOf(1, 2, 3, 4)
        ring.write(input)

        assertEquals(4, ring.availableBytes())
        assertArrayEquals(input, ring.snapshotLast(10))
        assertArrayEquals(byteArrayOf(3, 4), ring.snapshotLast(2))
    }

    @Test
    fun wrapAroundOverwritesOldestData() {
        val ring = AudioRingBuffer(capacityBytes = 8)
        ring.write(byteArrayOf(1, 2, 3, 4, 5, 6))
        ring.write(byteArrayOf(7, 8, 9, 10))

        assertEquals(8, ring.availableBytes())
        assertArrayEquals(byteArrayOf(3, 4, 5, 6, 7, 8, 9, 10), ring.snapshotLast(8))
        assertArrayEquals(byteArrayOf(7, 8, 9, 10), ring.snapshotLast(4))
    }

    @Test
    fun oversizeWriteKeepsOnlyNewestCapacityBytes() {
        val ring = AudioRingBuffer(capacityBytes = 6)
        ring.write(byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 9, 10))

        assertEquals(6, ring.availableBytes())
        assertArrayEquals(byteArrayOf(5, 6, 7, 8, 9, 10), ring.snapshotLast(6))
    }

    @Test
    fun oddByteRequestsAlignTo16BitSampleBoundary() {
        val ring = AudioRingBuffer(capacityBytes = 10)
        ring.write(byteArrayOf(10, 11, 12, 13, 14, 15))

        // İstenen 5 bayt -> 16-bit hizalama nedeniyle son 4 bayt döner
        assertArrayEquals(byteArrayOf(12, 13, 14, 15), ring.snapshotLast(5))
    }

    @Test
    fun clearResetsAvailableBytes() {
        val ring = AudioRingBuffer(capacityBytes = 8)
        ring.write(byteArrayOf(1, 2, 3, 4))
        ring.clear()

        assertEquals(0, ring.availableBytes())
        assertEquals(0, ring.snapshotLast(8).size)
    }

    @Test(expected = IllegalArgumentException::class)
    fun oddCapacityIsRejected() {
        AudioRingBuffer(capacityBytes = 7)
    }
}
