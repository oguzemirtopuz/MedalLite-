package com.oguzemirtopuz.medalliteaudio

import com.oguzemirtopuz.medalliteaudio.sync.LanSyncClient
import com.oguzemirtopuz.medalliteaudio.sync.PcClipItem
import org.junit.Assert.assertEquals
import org.junit.Test

class LanSyncClientTest {

    @Test
    fun buildBaseUrlTrimsWhitespace() {
        assertEquals("http://192.168.1.35:8765", LanSyncClient.buildBaseUrl(" 192.168.1.35 ", 8765))
    }

    @Test
    fun buildClipStreamUrlEncodesSpacesAndPin() {
        val url = LanSyncClient.buildClipStreamUrl("192.168.1.10", 8765, "123456", "My Clip 1.mp4")
        assertEquals("http://192.168.1.10:8765/api/clips/My%20Clip%201.mp4?pin=123456", url)
    }

    @Test
    fun pcClipItemFormatsSizeAndBadge() {
        val video = PcClipItem("Klip_1.mp4", 2 * 1024 * 1024L, 1_700_000_000L, true, "video/mp4")
        assertEquals("MP4", video.formatBadge)
        assertEquals("2.0 MB", video.formattedSize())

        val img = PcClipItem("SS_1.png", 512 * 1024L, 1_700_000_000L, false, "image/png")
        assertEquals("PNG", img.formatBadge)
        assertEquals("512 KB", img.formattedSize())
    }
}
