package com.oguzemirtopuz.medalliteaudio.sync

import android.content.Context
import android.net.Uri
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.util.Locale

data class PcClipItem(
    val name: String,
    val sizeBytes: Long,
    val createdAtSec: Long,
    val isVideo: Boolean,
    val mimeType: String
) {
    val formatBadge: String
        get() = name.substringAfterLast('.', "").uppercase(Locale.US).ifEmpty { if (isVideo) "MP4" else "IMG" }

    fun formattedSize(): String {
        val kb = sizeBytes / 1024.0
        return if (kb < 1024.0) String.format(Locale.US, "%.0f KB", kb)
        else String.format(Locale.US, "%.1f MB", kb / 1024.0)
    }
}

object LanSyncPrefs {
    private const val PREF_NAME = "medallite_lan_sync"
    private const val KEY_HOST = "pc_host"
    private const val KEY_PORT = "pc_port"
    private const val KEY_PIN = "pc_pin"
    private const val KEY_AUTO_UPLOAD = "auto_upload"

    fun getHost(ctx: Context): String =
        ctx.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE).getString(KEY_HOST, "") ?: ""

    fun getPort(ctx: Context): Int =
        ctx.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE).getInt(KEY_PORT, 8765)

    fun getPin(ctx: Context): String =
        ctx.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE).getString(KEY_PIN, "") ?: ""

    fun isAutoUpload(ctx: Context): Boolean =
        ctx.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE).getBoolean(KEY_AUTO_UPLOAD, false)

    fun save(ctx: Context, host: String, port: Int, pin: String, autoUpload: Boolean) {
        ctx.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE).edit()
            .putString(KEY_HOST, host.trim())
            .putInt(KEY_PORT, port.coerceIn(1024, 65535))
            .putString(KEY_PIN, pin.trim())
            .putBoolean(KEY_AUTO_UPLOAD, autoUpload)
            .apply()
    }

    fun isConfigured(ctx: Context): Boolean =
        getHost(ctx).isNotBlank() && getPin(ctx).isNotBlank()
}

/**
 * PC üzerindeki MedalLite LanSyncServer ile konuşan bağımlılıksız HTTP istemcisi.
 */
object LanSyncClient {

    private const val CONNECT_TIMEOUT_MS = 5000
    private const val READ_TIMEOUT_MS = 15000

    fun buildBaseUrl(host: String, port: Int): String =
        "http://${host.trim()}:$port"

    fun buildClipStreamUrl(host: String, port: Int, pin: String, fileName: String): String {
        val encName = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20")
        val encPin = URLEncoder.encode(pin.trim(), "UTF-8")
        return "${buildBaseUrl(host, port)}/api/clips/$encName?pin=$encPin"
    }

    fun ping(host: String, port: Int, pin: String): Result<String> = runCatching {
        val url = URL("${buildBaseUrl(host, port)}/api/ping")
        val conn = openConn(url, "GET", pin)
        try {
            val code = conn.responseCode
            val body = readBody(conn, code in 200..299)
            if (code !in 200..299) {
                throw IllegalStateException(parseError(body, code))
            }
            val json = JSONObject(body)
            "Bağlantı başarılı (${json.optString("app", "MedalLite")} v${json.optString("version", "?")})"
        } finally {
            conn.disconnect()
        }
    }

    fun listPcClips(host: String, port: Int, pin: String): Result<List<PcClipItem>> = runCatching {
        val url = URL("${buildBaseUrl(host, port)}/api/clips")
        val conn = openConn(url, "GET", pin)
        try {
            val code = conn.responseCode
            val body = readBody(conn, code in 200..299)
            if (code !in 200..299) {
                throw IllegalStateException(parseError(body, code))
            }
            val arr = JSONObject(body).optJSONArray("clips") ?: return@runCatching emptyList()
            val list = ArrayList<PcClipItem>(arr.length())
            for (i in 0 until arr.length()) {
                val obj = arr.optJSONObject(i) ?: continue
                list.add(
                    PcClipItem(
                        name = obj.optString("name"),
                        sizeBytes = obj.optLong("sizeBytes", 0L),
                        createdAtSec = obj.optLong("createdAtSec", 0L),
                        isVideo = obj.optBoolean("isVideo", true),
                        mimeType = obj.optString("mimeType", "video/mp4")
                    )
                )
            }
            list
        } finally {
            conn.disconnect()
        }
    }

    fun uploadAudioClip(
        context: Context,
        host: String,
        port: Int,
        pin: String,
        uri: Uri,
        fileName: String
    ): Result<String> = runCatching {
        val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
            ?: throw IllegalStateException("Dosya okunamadı.")

        val encName = URLEncoder.encode(fileName, "UTF-8")
        val url = URL("${buildBaseUrl(host, port)}/api/audio-clips?name=$encName")
        val conn = openConn(url, "POST", pin).apply {
            doOutput = true
            setFixedLengthStreamingMode(bytes.size)
            setRequestProperty("Content-Type", "application/octet-stream")
            setRequestProperty("X-File-Name", fileName)
        }
        try {
            BufferedOutputStream(conn.outputStream).use { out ->
                out.write(bytes)
                out.flush()
            }
            val code = conn.responseCode
            val body = readBody(conn, code in 200..299)
            if (code !in 200..299) {
                throw IllegalStateException(parseError(body, code))
            }
            JSONObject(body).optString("savedAs", fileName)
        } finally {
            conn.disconnect()
        }
    }

    private fun openConn(url: URL, method: String, pin: String): HttpURLConnection =
        (url.openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = CONNECT_TIMEOUT_MS
            readTimeout = READ_TIMEOUT_MS
            useCaches = false
            setRequestProperty("X-Medal-Pin", pin.trim())
        }

    private fun readBody(conn: HttpURLConnection, ok: Boolean): String {
        val stream = (if (ok) conn.inputStream else conn.errorStream) ?: return ""
        return BufferedInputStream(stream).bufferedReader(Charsets.UTF_8).use { it.readText() }
    }

    private fun parseError(body: String, code: Int): String = try {
        val msg = JSONObject(body).optString("error")
        if (msg.isNotBlank()) msg else "HTTP $code"
    } catch (_: Exception) {
        "HTTP $code"
    }
}
