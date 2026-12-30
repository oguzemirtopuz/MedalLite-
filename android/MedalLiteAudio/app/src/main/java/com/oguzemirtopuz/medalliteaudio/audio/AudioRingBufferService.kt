package com.oguzemirtopuz.medalliteaudio.audio

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Process
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import android.widget.Toast
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.oguzemirtopuz.medalliteaudio.MainActivity
import com.oguzemirtopuz.medalliteaudio.R
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

data class ServiceState(
    val isListening: Boolean = false,
    val bufferedSeconds: Int = 0,
    val targetSeconds: Int = 30,
    val quality: AudioQuality = AudioQuality.HIGH,
    val format: OutputFormat = OutputFormat.M4A
)

/**
 * Arka planda AudioRecord ile sürekli dairesel ses tamponu (Ring Buffer) tutan
 * ve SAVE_CLIP komutuyla son N saniyeyi diske kaydeden ön plan servisi.
 */
class AudioRingBufferService : Service() {

    companion object {
        const val ACTION_START = "com.oguzemirtopuz.medalliteaudio.START"
        const val ACTION_STOP = "com.oguzemirtopuz.medalliteaudio.STOP"
        const val ACTION_SAVE_CLIP = "com.oguzemirtopuz.medalliteaudio.SAVE_CLIP"
        const val ACTION_RELOAD_CONFIG = "com.oguzemirtopuz.medalliteaudio.RELOAD_CONFIG"

        private const val CHANNEL_ID = "medallite_audio_channel"
        private const val NOTIFICATION_ID = 4101

        private val _state = MutableStateFlow(ServiceState())
        val state: StateFlow<ServiceState> = _state.asStateFlow()

        private val _events = MutableSharedFlow<String>(extraBufferCapacity = 8)
        val events: SharedFlow<String> = _events.asSharedFlow()

        private val _clipSavedEvent = MutableSharedFlow<AudioClipItem>(extraBufferCapacity = 4)
        val clipSavedEvent: SharedFlow<AudioClipItem> = _clipSavedEvent.asSharedFlow()

        fun startIntent(context: Context): Intent =
            Intent(context, AudioRingBufferService::class.java).setAction(ACTION_START)

        fun stopIntent(context: Context): Intent =
            Intent(context, AudioRingBufferService::class.java).setAction(ACTION_STOP)

        fun saveClipIntent(context: Context): Intent =
            Intent(context, AudioRingBufferService::class.java).setAction(ACTION_SAVE_CLIP)

        fun reloadConfigIntent(context: Context): Intent =
            Intent(context, AudioRingBufferService::class.java).setAction(ACTION_RELOAD_CONFIG)
    }

    private val running = AtomicBoolean(false)
    private val saving = AtomicBoolean(false)
    private val saveExecutor = Executors.newSingleThreadExecutor()
    private val mainHandler = Handler(Looper.getMainLooper())

    @Volatile private var audioRecord: AudioRecord? = null
    @Volatile private var ringBuffer: AudioRingBuffer? = null
    @Volatile private var captureThread: Thread? = null
    @Volatile private var activeQuality: AudioQuality = AudioQuality.HIGH
    @Volatile private var activeDurationSec: Int = 30
    @Volatile private var activeFormat: OutputFormat = OutputFormat.M4A

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_START -> startCapture()
            ACTION_STOP -> {
                stopCapture()
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
            }
            ACTION_SAVE_CLIP -> {
                if (!running.get()) {
                    // Servis kapalıyken Bixby'e basılırsa kullanıcıya net bilgi ver ve durdur
                    vibrateError()
                    showToast(getString(R.string.msg_service_not_running))
                    stopSelf()
                } else {
                    saveLastClip()
                }
            }
            ACTION_RELOAD_CONFIG -> {
                if (running.get()) {
                    val newQuality = AppPrefs.getQuality(this)
                    val newDuration = AppPrefs.getDurationSeconds(this)
                    val newFormat = AppPrefs.getFormat(this)
                    activeFormat = newFormat
                    if (newQuality != activeQuality || newDuration != activeDurationSec) {
                        // Tampon boyutu veya örnekleme hızı değiştiyse temiz şekilde yeniden başlat
                        stopCapture()
                        startCapture()
                    } else {
                        publishState()
                        updateNotification()
                    }
                }
            }
        }
        return START_STICKY
    }

    @SuppressLint("MissingPermission")
    private fun startCapture() {
        if (running.get()) {
            updateNotification()
            return
        }

        val hasMicPerm = ContextCompat.checkSelfPermission(
            this,
            android.Manifest.permission.RECORD_AUDIO
        ) == PackageManager.PERMISSION_GRANTED
        if (!hasMicPerm) {
            showToast(getString(R.string.msg_mic_permission_required))
            stopSelf()
            return
        }

        activeQuality = AppPrefs.getQuality(this)
        activeDurationSec = AppPrefs.getDurationSeconds(this)
        activeFormat = AppPrefs.getFormat(this)

        val notification = buildNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(
                NOTIFICATION_ID,
                notification,
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
                } else {
                    0
                }
            )
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }

        val sampleRate = activeQuality.sampleRate
        val channelConfig = AudioFormat.CHANNEL_IN_MONO
        val encoding = AudioFormat.ENCODING_PCM_16BIT

        val minBuf = AudioRecord.getMinBufferSize(sampleRate, channelConfig, encoding)
        if (minBuf <= 0) {
            showToast(getString(R.string.msg_audio_init_failed))
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return
        }

        val recordBufSize = maxOf(minBuf * 2, sampleRate / 5 * 2) // en az 200 ms iç tampon
        val recorder = try {
            AudioRecord(
                MediaRecorder.AudioSource.MIC,
                sampleRate,
                channelConfig,
                encoding,
                recordBufSize
            )
        } catch (_: Exception) {
            null
        }

        if (recorder == null || recorder.state != AudioRecord.STATE_INITIALIZED) {
            recorder?.release()
            showToast(getString(R.string.msg_audio_init_failed))
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return
        }

        // 16-bit mono PCM: saniyede sampleRate * 2 bayt
        val capacityBytes = sampleRate * 2 * activeDurationSec
        val buffer = AudioRingBuffer(capacityBytes)

        audioRecord = recorder
        ringBuffer = buffer
        running.set(true)

        try {
            recorder.startRecording()
        } catch (_: Exception) {
            running.set(false)
            recorder.release()
            audioRecord = null
            ringBuffer = null
            showToast(getString(R.string.msg_audio_init_failed))
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return
        }

        publishState()

        captureThread = Thread({
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
            val chunk = ByteArray(recordBufSize)
            var lastNotifyMs = 0L

            while (running.get()) {
                val read = try {
                    recorder.read(chunk, 0, chunk.size)
                } catch (_: Exception) {
                    break
                }

                if (read > 0) {
                    buffer.write(chunk, 0, read)
                    val now = System.currentTimeMillis()
                    if (now - lastNotifyMs >= 500L) {
                        lastNotifyMs = now
                        publishState()
                    }
                } else if (read < 0) {
                    // Mikrofon geçici olarak meşgulse kısa bekle
                    try { Thread.sleep(25) } catch (_: InterruptedException) { break }
                }
            }
        }, "MedalLite-AudioRing").apply { start() }
    }

    private fun stopCapture() {
        running.set(false)
        val rec = audioRecord
        audioRecord = null
        try { rec?.stop() } catch (_: Exception) {}
        try { captureThread?.join(500) } catch (_: Exception) {}
        captureThread = null
        try { rec?.release() } catch (_: Exception) {}
        ringBuffer = null
        publishState()
    }

    private fun saveLastClip() {
        val buf = ringBuffer
        if (buf == null || buf.availableBytes() < activeQuality.sampleRate * 2) {
            vibrateError()
            showToast(getString(R.string.msg_buffer_empty))
            _events.tryEmit(getString(R.string.msg_buffer_empty))
            return
        }

        if (!saving.compareAndSet(false, true)) {
            showToast(getString(R.string.msg_already_saving))
            return
        }

        val qualitySnapshot = activeQuality
        val formatSnapshot = activeFormat
        val targetBytes = qualitySnapshot.sampleRate * 2 * activeDurationSec
        val pcmSnapshot = buf.snapshotLast(targetBytes)

        saveExecutor.execute {
            try {
                val item = ClipStorage.saveClip(this, pcmSnapshot, qualitySnapshot, formatSnapshot)
                vibrateSuccess()
                val msg = getString(R.string.msg_clip_saved, item.formattedDuration())
                showToast(msg)
                _events.tryEmit(msg)
                _clipSavedEvent.tryEmit(item)
            } catch (e: Exception) {
                vibrateError()
                val msg = getString(R.string.msg_clip_save_error, e.message ?: "Bilinmeyen hata")
                showToast(msg)
                _events.tryEmit(msg)
            } finally {
                saving.set(false)
            }
        }
    }

    private fun publishState() {
        val buf = ringBuffer
        val bytesPerSec = activeQuality.sampleRate * 2
        val bufferedSec = if (buf != null && bytesPerSec > 0) {
            (buf.availableBytes() / bytesPerSec).coerceIn(0, activeDurationSec)
        } else {
            0
        }
        _state.value = ServiceState(
            isListening = running.get(),
            bufferedSeconds = bufferedSec,
            targetSeconds = activeDurationSec,
            quality = activeQuality,
            format = activeFormat
        )
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val nm = getSystemService(NotificationManager::class.java)
            val channel = NotificationChannel(
                CHANNEL_ID,
                getString(R.string.notif_channel_name),
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = getString(R.string.notif_channel_desc)
                setShowBadge(false)
            }
            nm.createNotificationChannel(channel)
        }
    }

    private fun buildNotification(): Notification {
        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val saveIntent = PendingIntent.getService(
            this,
            1,
            saveClipIntent(this),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val stopIntent = PendingIntent.getService(
            this,
            2,
            stopIntent(this),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val text = getString(
            R.string.notif_listening_text,
            activeDurationSec,
            activeQuality.labelTr
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_mic_stat)
            .setContentTitle(getString(R.string.app_name))
            .setContentText(text)
            .setContentIntent(openIntent)
            .setOngoing(true)
            .setSilent(true)
            .addAction(0, getString(R.string.action_save_clip), saveIntent)
            .addAction(0, getString(R.string.action_stop), stopIntent)
            .build()
    }

    private fun updateNotification() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.notify(NOTIFICATION_ID, buildNotification())
    }

    private fun vibrateSuccess() {
        val vibrator = getSystemVibrator() ?: return
        try {
            // Kısa çift onay titreşimi
            vibrator.vibrate(VibrationEffect.createWaveform(longArrayOf(0, 45, 55, 65), -1))
        } catch (_: Exception) {}
    }

    private fun vibrateError() {
        val vibrator = getSystemVibrator() ?: return
        try {
            vibrator.vibrate(VibrationEffect.createOneShot(180, VibrationEffect.DEFAULT_AMPLITUDE))
        } catch (_: Exception) {}
    }

    @Suppress("DEPRECATION")
    private fun getSystemVibrator(): Vibrator? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            getSystemService(VibratorManager::class.java)?.defaultVibrator
        } else {
            getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
        }

    private fun showToast(msg: String) {
        mainHandler.post {
            Toast.makeText(applicationContext, msg, Toast.LENGTH_SHORT).show()
        }
    }

    override fun onDestroy() {
        stopCapture()
        saveExecutor.shutdownNow()
        super.onDestroy()
    }
}
