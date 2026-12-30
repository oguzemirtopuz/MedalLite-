package com.oguzemirtopuz.medalliteaudio

import android.app.Activity
import android.os.Bundle
import android.widget.Toast
import com.oguzemirtopuz.medalliteaudio.audio.AudioRingBufferService

/**
 * Samsung Bixby tuşu (Modlar ve Rutinler / Good Lock RegiStar) veya ana ekran kısayolu
 * tarafından çağrılan görünmez tetikleyici Activity.
 * Açılır açılmaz servise SAVE_CLIP komutu gönderir ve anında kapanır.
 */
class SaveClipActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (!AudioRingBufferService.state.value.isListening) {
            Toast.makeText(
                applicationContext,
                getString(R.string.msg_service_not_running),
                Toast.LENGTH_SHORT
            ).show()
        } else {
            try {
                startService(AudioRingBufferService.saveClipIntent(applicationContext))
            } catch (_: Exception) {
                Toast.makeText(
                    applicationContext,
                    getString(R.string.msg_service_not_running),
                    Toast.LENGTH_SHORT
                ).show()
            }
        }
        finish()
        @Suppress("DEPRECATION")
        overridePendingTransition(0, 0)
    }
}
