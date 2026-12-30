package com.oguzemirtopuz.medalliteaudio.audio

/**
 * Sabit boyutlu, iş parçacığı güvenli dairesel PCM ses tamponu (Ring Buffer).
 * Örnek: 48 kHz × 16-bit (2 byte) mono için 30 sn = 2.88 MB RAM.
 */
class AudioRingBuffer(
    val capacityBytes: Int
) {
    init {
        require(capacityBytes > 0 && capacityBytes % 2 == 0) {
            "Tampon boyutu pozitif ve 2'nin katı olmalıdır."
        }
    }

    private val buffer = ByteArray(capacityBytes)
    private val lock = Any()
    private var writePos = 0
    private var filledBytes = 0

    /**
     * Ham PCM baytlarını dairesel tampona yazar. Kapasite aşılırsa en eski veri üzerine yazılır.
     */
    fun write(data: ByteArray, offset: Int = 0, length: Int = data.size) {
        if (length <= 0) return
        require(offset >= 0 && offset + length <= data.size) { "Geçersiz yazma aralığı." }

        synchronized(lock) {
            // Gelen veri tüm kapasiteden büyükse yalnızca en son capacityBytes kadarını sakla
            var srcOffset = offset
            var remaining = length
            if (remaining >= capacityBytes) {
                srcOffset = offset + (remaining - capacityBytes)
                remaining = capacityBytes
                writePos = 0
                filledBytes = 0
            }

            val firstChunk = minOf(remaining, capacityBytes - writePos)
            System.arraycopy(data, srcOffset, buffer, writePos, firstChunk)
            val secondChunk = remaining - firstChunk
            if (secondChunk > 0) {
                System.arraycopy(data, srcOffset + firstChunk, buffer, 0, secondChunk)
            }

            writePos = (writePos + remaining) % capacityBytes
            filledBytes = (filledBytes + remaining).coerceAtMost(capacityBytes)
        }
    }

    /**
     * Şu anda tamponda tutulan geçerli bayt sayısını döndürür.
     */
    fun availableBytes(): Int = synchronized(lock) { filledBytes }

    /**
     * Son [requestedBytes] kadar PCM verisini kronolojik sırayla (eskiden yeniye) kopyalar.
     * 16-bit örnek hizalamasını korur (dönen uzunluk her zaman çifttir).
     */
    fun snapshotLast(requestedBytes: Int = capacityBytes): ByteArray {
        if (requestedBytes <= 0) return ByteArray(0)

        synchronized(lock) {
            if (filledBytes <= 0) return ByteArray(0)

            var count = minOf(requestedBytes, filledBytes)
            // 16-bit PCM örnek bütünlüğü için çift bayt hizalaması
            count -= (count % 2)
            if (count <= 0) return ByteArray(0)

            val out = ByteArray(count)
            var readStart = writePos - count
            if (readStart < 0) readStart += capacityBytes

            val firstChunk = minOf(count, capacityBytes - readStart)
            System.arraycopy(buffer, readStart, out, 0, firstChunk)
            val secondChunk = count - firstChunk
            if (secondChunk > 0) {
                System.arraycopy(buffer, 0, out, firstChunk, secondChunk)
            }
            return out
        }
    }

    /**
     * Tamponu sıfırlar.
     */
    fun clear() {
        synchronized(lock) {
            writePos = 0
            filledBytes = 0
        }
    }
}
