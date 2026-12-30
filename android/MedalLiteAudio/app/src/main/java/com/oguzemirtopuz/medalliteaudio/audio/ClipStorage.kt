package com.oguzemirtopuz.medalliteaudio.audio

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Ses kliplerini MediaStore (Music/MedalLiteAudio/) üzerinde saklar, listeler ve siler.
 * Özel isimler ve favori işaretleri yerel metadata.json dosyasında tutulur.
 */
object ClipStorage {
    const val RELATIVE_FOLDER = "Music/MedalLiteAudio"
    private const val META_FILE = "clips_metadata.json"

    private data class MetaEntry(var displayName: String? = null, var isFavorite: Boolean = false)

    private fun readMetadata(context: Context): MutableMap<String, MetaEntry> {
        val file = File(context.filesDir, META_FILE)
        val map = mutableMapOf<String, MetaEntry>()
        if (!file.exists()) return map

        return try {
            val root = JSONObject(file.readText(Charsets.UTF_8))
            val keys = root.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                val obj = root.optJSONObject(k) ?: continue
                val name = obj.optString("displayName").takeIf { it.isNotBlank() }
                val fav = obj.optBoolean("isFavorite", false)
                map[k] = MetaEntry(name, fav)
            }
            map
        } catch (_: Exception) {
            mutableMapOf()
        }
    }

    private fun writeMetadata(context: Context, map: Map<String, MetaEntry>) {
        try {
            val root = JSONObject()
            for ((k, v) in map) {
                val obj = JSONObject()
                if (!v.displayName.isNullOrBlank()) obj.put("displayName", v.displayName)
                obj.put("isFavorite", v.isFavorite)
                root.put(k, obj)
            }
            File(context.filesDir, META_FILE).writeText(root.toString(2), Charsets.UTF_8)
        } catch (_: Exception) {
            // Yazma hatası uygulamayı çökertmesin
        }
    }

    fun saveClip(
        context: Context,
        pcmData: ByteArray,
        quality: AudioQuality,
        format: OutputFormat
    ): AudioClipItem {
        val stamp = SimpleDateFormat("yyyy-MM-dd_HH-mm-ss", Locale.US).format(Date())
        val durationMs = (pcmData.size / 2L) * 1000L / quality.sampleRate

        var actualFormat = format
        var tempM4a: File? = null
        var exactSizeBytes: Long

        if (format == OutputFormat.M4A) {
            tempM4a = File(context.cacheDir, "enc_${System.nanoTime()}.m4a")
            try {
                M4aEncoder.encodePcmToM4a(pcmData, quality.sampleRate, quality.aacBitrate, tempM4a)
                exactSizeBytes = tempM4a.length()
            } catch (_: Exception) {
                // Nadir cihazlarda AAC kodlayıcı hata verirse kaydı kaybetmemek için WAV'a dön
                tempM4a.delete()
                tempM4a = null
                actualFormat = OutputFormat.WAV
                exactSizeBytes = (pcmData.size + WavWriter.HEADER_SIZE).toLong()
            }
        } else {
            exactSizeBytes = (pcmData.size + WavWriter.HEADER_SIZE).toLong()
        }

        val fileName = "SesKlip_${stamp}.${actualFormat.extension}"
        val resolver = context.contentResolver
        val values = ContentValues().apply {
            put(MediaStore.Audio.Media.DISPLAY_NAME, fileName)
            put(MediaStore.Audio.Media.TITLE, fileName.substringBeforeLast('.'))
            put(MediaStore.Audio.Media.MIME_TYPE, actualFormat.mimeType)
            put(MediaStore.Audio.Media.RELATIVE_PATH, RELATIVE_FOLDER)
            put(MediaStore.Audio.Media.IS_MUSIC, 1)
            put(MediaStore.Audio.Media.DURATION, durationMs)
            put(MediaStore.Audio.Media.IS_PENDING, 1)
        }

        val uri = resolver.insert(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, values)
            ?: run {
                tempM4a?.delete()
                throw IllegalStateException("MediaStore kaydı oluşturulamadı.")
            }

        try {
            resolver.openOutputStream(uri)?.use { out ->
                if (tempM4a != null) {
                    FileInputStream(tempM4a).use { input -> input.copyTo(out) }
                    out.flush()
                } else {
                    WavWriter.write(pcmData, quality.sampleRate, out, channels = 1, bitsPerSample = 16)
                }
            } ?: throw IllegalStateException("Çıktı akışı açılamadı.")

            val doneValues = ContentValues().apply {
                put(MediaStore.Audio.Media.IS_PENDING, 0)
            }
            resolver.update(uri, doneValues, null, null)

            return AudioClipItem(
                id = ContentUris.parseId(uri),
                uri = uri,
                fileName = fileName,
                displayName = fileName.substringBeforeLast('.'),
                durationMs = durationMs,
                sizeBytes = exactSizeBytes,
                createdAtSec = System.currentTimeMillis() / 1000L,
                mimeType = actualFormat.mimeType,
                isFavorite = false
            )
        } catch (e: Exception) {
            try { resolver.delete(uri, null, null) } catch (_: Exception) {}
            throw e
        } finally {
            tempM4a?.let { if (it.exists()) it.delete() }
        }
    }

    fun listClips(context: Context): List<AudioClipItem> {
        val meta = readMetadata(context)
        val result = mutableListOf<AudioClipItem>()

        val projection = arrayOf(
            MediaStore.Audio.Media._ID,
            MediaStore.Audio.Media.DISPLAY_NAME,
            MediaStore.Audio.Media.DURATION,
            MediaStore.Audio.Media.SIZE,
            MediaStore.Audio.Media.DATE_ADDED,
            MediaStore.Audio.Media.MIME_TYPE,
            MediaStore.Audio.Media.RELATIVE_PATH
        )

        val selection = "${MediaStore.Audio.Media.RELATIVE_PATH} LIKE ?"
        val selectionArgs = arrayOf("${Environment.DIRECTORY_MUSIC}/MedalLiteAudio%")
        val sortOrder = "${MediaStore.Audio.Media.DATE_ADDED} DESC"

        context.contentResolver.query(
            MediaStore.Audio.Media.EXTERNAL_CONTENT_URI,
            projection,
            selection,
            selectionArgs,
            sortOrder
        )?.use { cursor ->
            val idCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media._ID)
            val nameCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.DISPLAY_NAME)
            val durCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.DURATION)
            val sizeCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.SIZE)
            val dateCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.DATE_ADDED)
            val mimeCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.MIME_TYPE)

            while (cursor.moveToNext()) {
                val id = cursor.getLong(idCol)
                val fileName = cursor.getString(nameCol) ?: continue
                val entry = meta[fileName]
                val uri = ContentUris.withAppendedId(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, id)

                result.add(
                    AudioClipItem(
                        id = id,
                        uri = uri,
                        fileName = fileName,
                        displayName = entry?.displayName?.takeIf { it.isNotBlank() }
                            ?: fileName.substringBeforeLast('.'),
                        durationMs = cursor.getLong(durCol),
                        sizeBytes = cursor.getLong(sizeCol),
                        createdAtSec = cursor.getLong(dateCol),
                        mimeType = cursor.getString(mimeCol) ?: "audio/mp4",
                        isFavorite = entry?.isFavorite ?: false
                    )
                )
            }
        }

        return result
    }

    fun setDisplayName(context: Context, fileName: String, newName: String) {
        val meta = readMetadata(context)
        val entry = meta.getOrPut(fileName) { MetaEntry() }
        entry.displayName = newName.trim()
        writeMetadata(context, meta)
    }

    fun setFavorite(context: Context, fileName: String, isFavorite: Boolean) {
        val meta = readMetadata(context)
        val entry = meta.getOrPut(fileName) { MetaEntry() }
        entry.isFavorite = isFavorite
        writeMetadata(context, meta)
    }

    fun deleteClip(context: Context, item: AudioClipItem): Boolean {
        val deleted = try {
            context.contentResolver.delete(item.uri, null, null) > 0
        } catch (_: Exception) {
            false
        }
        if (deleted) {
            val meta = readMetadata(context)
            if (meta.remove(item.fileName) != null) {
                writeMetadata(context, meta)
            }
        }
        return deleted
    }
}
