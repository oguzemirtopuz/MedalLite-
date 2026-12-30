package com.oguzemirtopuz.medalliteaudio.audio

import android.content.Context
import android.net.Uri

/**
 * Ses kayıt kalite ön ayarları (tümü 16-bit mono PCM olarak yakalanır).
 */
enum class AudioQuality(
    val id: String,
    val labelTr: String,
    val sampleRate: Int,
    val aacBitrate: Int
) {
    LOW("low", "Düşük", 22050, 64_000),
    MEDIUM("medium", "Orta", 44100, 128_000),
    HIGH("high", "Yüksek", 48000, 192_000);

    companion object {
        fun fromId(id: String?): AudioQuality =
            entries.firstOrNull { it.id == id } ?: HIGH
    }
}

/**
 * Çıktı ses dosyası formatı.
 */
enum class OutputFormat(
    val id: String,
    val labelTr: String,
    val extension: String,
    val mimeType: String
) {
    M4A("m4a", "M4A", "m4a", "audio/mp4"),
    WAV("wav", "WAV", "wav", "audio/wav");

    companion object {
        fun fromId(id: String?): OutputFormat =
            entries.firstOrNull { it.id == id } ?: M4A
    }
}

/**
 * Desteklenen klip süreleri (saniye).
 */
val SUPPORTED_DURATIONS = listOf(15, 30, 60, 120)

/**
 * Galeride listelenen bir ses klibi öğesi.
 */
data class AudioClipItem(
    val id: Long,
    val uri: Uri,
    val fileName: String,
    val displayName: String,
    val durationMs: Long,
    val sizeBytes: Long,
    val createdAtSec: Long,
    val mimeType: String,
    val isFavorite: Boolean
) {
    val isWav: Boolean
        get() = fileName.endsWith(".wav", ignoreCase = true)

    val formatBadge: String
        get() = if (isWav) "WAV" else "M4A"

    fun formattedSize(): String {
        val kb = sizeBytes / 1024.0
        return if (kb >= 1024.0) {
            String.format("%.2f MB", kb / 1024.0)
        } else {
            String.format("%.0f KB", kb)
        }
    }

    fun formattedDuration(): String {
        val totalSec = (durationMs / 1000L).coerceAtLeast(0L)
        val min = totalSec / 60L
        val sec = totalSec % 60L
        return String.format("%02d:%02d", min, sec)
    }
}

/**
 * Kullanıcı tercihlerini SharedPreferences üzerinde saklar.
 */
object AppPrefs {
    private const val PREF_NAME = "medallite_audio_prefs"
    private const val KEY_DURATION_SEC = "clip_duration_sec"
    private const val KEY_QUALITY = "audio_quality"
    private const val KEY_FORMAT = "output_format"

    fun getDurationSeconds(context: Context): Int {
        val raw = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .getInt(KEY_DURATION_SEC, 30)
        return if (raw in SUPPORTED_DURATIONS) raw else 30
    }

    fun setDurationSeconds(context: Context, seconds: Int) {
        val safe = if (seconds in SUPPORTED_DURATIONS) seconds else 30
        context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .edit()
            .putInt(KEY_DURATION_SEC, safe)
            .apply()
    }

    fun getQuality(context: Context): AudioQuality {
        val raw = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .getString(KEY_QUALITY, AudioQuality.HIGH.id)
        return AudioQuality.fromId(raw)
    }

    fun setQuality(context: Context, quality: AudioQuality) {
        context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_QUALITY, quality.id)
            .apply()
    }

    fun getFormat(context: Context): OutputFormat {
        val raw = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .getString(KEY_FORMAT, OutputFormat.M4A.id)
        return OutputFormat.fromId(raw)
    }

    fun setFormat(context: Context, format: OutputFormat) {
        context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_FORMAT, format.id)
            .apply()
    }
}
