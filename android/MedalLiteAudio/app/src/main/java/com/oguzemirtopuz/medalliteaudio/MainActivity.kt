package com.oguzemirtopuz.medalliteaudio

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.media.MediaPlayer
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.View
import android.graphics.BitmapFactory
import android.widget.CheckBox
import android.widget.EditText
import android.widget.ImageView
import android.widget.TextView
import android.widget.Toast
import java.net.HttpURLConnection
import java.net.URL
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import com.google.android.material.chip.Chip
import com.oguzemirtopuz.medalliteaudio.audio.AppPrefs
import com.oguzemirtopuz.medalliteaudio.audio.AudioClipItem
import com.oguzemirtopuz.medalliteaudio.audio.AudioQuality
import com.oguzemirtopuz.medalliteaudio.audio.AudioRingBufferService
import com.oguzemirtopuz.medalliteaudio.audio.ClipStorage
import com.oguzemirtopuz.medalliteaudio.audio.OutputFormat
import com.oguzemirtopuz.medalliteaudio.audio.SUPPORTED_DURATIONS
import com.oguzemirtopuz.medalliteaudio.audio.ServiceState
import com.oguzemirtopuz.medalliteaudio.databinding.ActivityMainBinding
import com.oguzemirtopuz.medalliteaudio.sync.LanSyncClient
import com.oguzemirtopuz.medalliteaudio.sync.LanSyncPrefs
import com.oguzemirtopuz.medalliteaudio.sync.PcClipItem
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var adapter: ClipsAdapter
    private lateinit var pcAdapter: PcClipsAdapter

    private var allClips: List<AudioClipItem> = emptyList()
    private var pcClips: List<PcClipItem> = emptyList()
    private var activeTab: Int = TAB_ALL // 0: Tümü, 1: Favoriler, 2: PC

    companion object {
        private const val TAB_ALL = 0
        private const val TAB_FAV = 1
        private const val TAB_PC = 2
    }

    private var mediaPlayer: MediaPlayer? = null
    private var playingUri: Uri? = null

    private val permissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { results ->
        val micGranted = results[Manifest.permission.RECORD_AUDIO] == true || hasMicPermission()
        if (micGranted) {
            startListeningService()
        } else {
            Toast.makeText(this, getString(R.string.msg_mic_permission_required), Toast.LENGTH_LONG).show()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        setupRecyclerView()
        setupControls()
        observeService()
        loadClips()
    }

    override fun onResume() {
        super.onResume()
        loadClips()
    }

    override fun onStop() {
        // Uygulama arka plana geçince oynatılan ses klibini güvenle durdur
        stopPlayback()
        super.onStop()
    }

    override fun onDestroy() {
        stopPlayback()
        super.onDestroy()
    }

    private fun setupRecyclerView() {
        adapter = ClipsAdapter(
            onPlayToggle = ::togglePlayback,
            onFavoriteToggle = ::toggleFavorite,
            onRename = ::showRenameDialog,
            onUploadPc = ::uploadClipToPc,
            onShare = ::shareClip,
            onDelete = ::confirmDelete
        )
        pcAdapter = PcClipsAdapter(onOpen = ::openPcClip)
        binding.recyclerClips.layoutManager = LinearLayoutManager(this)
        binding.recyclerClips.adapter = adapter
    }

    private fun setupControls() {
        // Başlat / Durdur anahtarı
        binding.btnToggleService.setOnClickListener {
            if (AudioRingBufferService.state.value.isListening) {
                startService(AudioRingBufferService.stopIntent(this))
            } else {
                ensurePermissionsAndStart()
            }
        }

        // Manuel "Klip Al" butonu
        binding.btnSaveNow.setOnClickListener {
            if (!AudioRingBufferService.state.value.isListening) {
                Toast.makeText(this, getString(R.string.msg_service_not_running), Toast.LENGTH_SHORT).show()
                return@setOnClickListener
            }
            startService(AudioRingBufferService.saveClipIntent(this))
        }

        // Süre seçimi (15 / 30 / 60 / 120 sn)
        val savedDuration = AppPrefs.getDurationSeconds(this)
        SUPPORTED_DURATIONS.forEach { sec ->
            val chip = Chip(this).apply {
                text = "${sec} sn"
                isCheckable = true
                isChecked = sec == savedDuration
                setChipBackgroundColorResource(R.color.chip_bg_selector)
                setTextColor(ContextCompat.getColorStateList(this@MainActivity, R.color.chip_text_selector))
                setOnClickListener {
                    AppPrefs.setDurationSeconds(this@MainActivity, sec)
                    notifyServiceConfigChanged()
                }
            }
            binding.chipGroupDuration.addView(chip)
        }

        // Kalite seçimi (Düşük / Orta / Yüksek)
        val savedQuality = AppPrefs.getQuality(this)
        AudioQuality.entries.forEach { q ->
            val chip = Chip(this).apply {
                text = q.labelTr
                isCheckable = true
                isChecked = q == savedQuality
                setChipBackgroundColorResource(R.color.chip_bg_selector)
                setTextColor(ContextCompat.getColorStateList(this@MainActivity, R.color.chip_text_selector))
                setOnClickListener {
                    AppPrefs.setQuality(this@MainActivity, q)
                    notifyServiceConfigChanged()
                }
            }
            binding.chipGroupQuality.addView(chip)
        }

        // Format seçimi (M4A / WAV)
        val savedFormat = AppPrefs.getFormat(this)
        OutputFormat.entries.forEach { fmt ->
            val chip = Chip(this).apply {
                text = if (fmt == OutputFormat.M4A) "M4A (Küçük)" else "WAV (Anında)"
                isCheckable = true
                isChecked = fmt == savedFormat
                setChipBackgroundColorResource(R.color.chip_bg_selector)
                setTextColor(ContextCompat.getColorStateList(this@MainActivity, R.color.chip_text_selector))
                setOnClickListener {
                    AppPrefs.setFormat(this@MainActivity, fmt)
                    notifyServiceConfigChanged()
                }
            }
            binding.chipGroupFormat.addView(chip)
        }

        // Filtreler (Tümü / Favoriler / PC)
        binding.chipFilterAll.setOnClickListener {
            activeTab = TAB_ALL
            applyFilter()
        }
        binding.chipFilterFav.setOnClickListener {
            activeTab = TAB_FAV
            applyFilter()
        }
        binding.chipFilterPc.setOnClickListener {
            activeTab = TAB_PC
            stopPlayback()
            loadPcClips()
        }

        // PC Yerel Ağ Senkron ayarları & Bixby / Pil rehberi
        binding.btnPcSync.setOnClickListener { showPcSyncDialog() }
        binding.btnBixbyGuide.setOnClickListener { showBixbyGuideDialog() }
    }

    private fun observeService() {
        lifecycleScope.launch {
            AudioRingBufferService.state.collect { renderServiceState(it) }
        }
        lifecycleScope.launch {
            AudioRingBufferService.clipSavedEvent.collect {
                loadClips(autoUploadNewest = LanSyncPrefs.isAutoUpload(this@MainActivity))
            }
        }
    }

    private fun renderServiceState(st: ServiceState) {
        if (st.isListening) {
            binding.statusDot.backgroundTintList =
                ContextCompat.getColorStateList(this, R.color.accent_red)
            binding.txtStatus.text = getString(R.string.status_listening)
            binding.txtBufferInfo.text = getString(
                R.string.buffer_status_fmt,
                st.bufferedSeconds,
                st.targetSeconds,
                st.quality.labelTr,
                st.format.labelTr
            )
            binding.btnToggleService.text = getString(R.string.action_stop)
            binding.btnSaveNow.isEnabled = true
        } else {
            binding.statusDot.backgroundTintList =
                ContextCompat.getColorStateList(this, R.color.text_muted)
            binding.txtStatus.text = getString(R.string.status_stopped)
            binding.txtBufferInfo.text = getString(R.string.buffer_stopped_hint)
            binding.btnToggleService.text = getString(R.string.action_start)
            binding.btnSaveNow.isEnabled = false
        }
    }

    private fun ensurePermissionsAndStart() {
        val missing = mutableListOf<String>()
        if (!hasMicPermission()) {
            missing.add(Manifest.permission.RECORD_AUDIO)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            missing.add(Manifest.permission.POST_NOTIFICATIONS)
        }

        if (missing.isEmpty()) {
            startListeningService()
        } else {
            permissionLauncher.launch(missing.toTypedArray())
        }
    }

    private fun hasMicPermission(): Boolean =
        ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    private fun startListeningService() {
        ContextCompat.startForegroundService(this, AudioRingBufferService.startIntent(this))
    }

    private fun notifyServiceConfigChanged() {
        if (AudioRingBufferService.state.value.isListening) {
            startService(AudioRingBufferService.reloadConfigIntent(this))
        }
    }

    private fun loadClips(autoUploadNewest: Boolean = false) {
        lifecycleScope.launch {
            val loaded = withContext(Dispatchers.IO) {
                ClipStorage.listClips(this@MainActivity)
            }
            allClips = loaded
            applyFilter()
            if (autoUploadNewest && loaded.isNotEmpty() && LanSyncPrefs.isConfigured(this@MainActivity)) {
                uploadClipToPc(loaded.first(), silentIfUnreachable = true)
            }
        }
    }

    private fun applyFilter() {
        if (activeTab == TAB_PC) {
            binding.recyclerClips.adapter = pcAdapter
            pcAdapter.submitList(pcClips)
            binding.txtEmpty.visibility = if (pcClips.isEmpty()) View.VISIBLE else View.GONE
            binding.txtEmpty.text = if (!LanSyncPrefs.isConfigured(this)) {
                getString(R.string.empty_pc_not_configured)
            } else {
                getString(R.string.empty_pc_clips)
            }
            return
        }

        binding.recyclerClips.adapter = adapter
        val filtered = if (activeTab == TAB_FAV) allClips.filter { it.isFavorite } else allClips
        adapter.submitList(filtered, playingUri?.toString())
        binding.txtEmpty.visibility = if (filtered.isEmpty()) View.VISIBLE else View.GONE
        binding.txtEmpty.text = if (activeTab == TAB_FAV) {
            getString(R.string.empty_favorites)
        } else {
            getString(R.string.empty_clips)
        }
    }

    private fun loadPcClips() {
        if (!LanSyncPrefs.isConfigured(this)) {
            pcClips = emptyList()
            applyFilter()
            return
        }
        binding.recyclerClips.adapter = pcAdapter
        binding.txtEmpty.visibility = View.VISIBLE
        binding.txtEmpty.text = getString(R.string.msg_pc_loading)

        val host = LanSyncPrefs.getHost(this)
        val port = LanSyncPrefs.getPort(this)
        val pin = LanSyncPrefs.getPin(this)

        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) {
                LanSyncClient.listPcClips(host, port, pin)
            }
            res.onSuccess { list ->
                pcClips = list
                applyFilter()
            }.onFailure { err ->
                pcClips = emptyList()
                applyFilter()
                binding.txtEmpty.visibility = View.VISIBLE
                binding.txtEmpty.text = "PC'ye bağlanılamadı: ${err.message}"
            }
        }
    }

    private fun openPcClip(item: PcClipItem) {
        if (!LanSyncPrefs.isConfigured(this)) return
        val host = LanSyncPrefs.getHost(this)
        val port = LanSyncPrefs.getPort(this)
        val pin = LanSyncPrefs.getPin(this)
        val url = LanSyncClient.buildClipStreamUrl(host, port, pin, item.name)

        // PNG / JPG görselleri Galeri HTTP akışını desteklemediği için uygulama içinde göster
        if (!item.isVideo) {
            Toast.makeText(this, "Görsel yükleniyor…", Toast.LENGTH_SHORT).show()
            lifecycleScope.launch {
                val res = withContext(Dispatchers.IO) {
                    runCatching {
                        val conn = (URL(url).openConnection() as HttpURLConnection).apply {
                            connectTimeout = 5000
                            readTimeout = 15000
                            setRequestProperty("X-Medal-Pin", pin)
                        }
                        try {
                            if (conn.responseCode !in 200..299) {
                                throw IllegalStateException("HTTP ${conn.responseCode}")
                            }
                            val bytes = conn.inputStream.use { it.readBytes() }
                            BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
                                ?: throw IllegalStateException("Görsel açılamadı.")
                        } finally {
                            conn.disconnect()
                        }
                    }
                }
                res.onSuccess { bmp ->
                    val imgView = ImageView(this@MainActivity).apply {
                        setImageBitmap(bmp)
                        adjustViewBounds = true
                        scaleType = ImageView.ScaleType.FIT_CENTER
                        setPadding(16, 16, 16, 16)
                    }
                    AlertDialog.Builder(this@MainActivity)
                        .setTitle(item.name.substringBeforeLast('.'))
                        .setView(imgView)
                        .setPositiveButton(R.string.action_close, null)
                        .show()
                }.onFailure { err ->
                    Toast.makeText(
                        this@MainActivity,
                        "Görsel yüklenemedi: ${err.message}",
                        Toast.LENGTH_LONG
                    ).show()
                }
            }
            return
        }

        try {
            val intent = Intent(Intent.ACTION_VIEW).apply {
                setDataAndType(Uri.parse(url), item.mimeType)
            }
            startActivity(intent)
        } catch (_: Exception) {
            Toast.makeText(this, "Klip oynatıcı açılamadı.", Toast.LENGTH_SHORT).show()
        }
    }

    private fun uploadClipToPc(item: AudioClipItem, silentIfUnreachable: Boolean = false) {
        if (!LanSyncPrefs.isConfigured(this)) {
            if (!silentIfUnreachable) showPcSyncDialog()
            return
        }
        val host = LanSyncPrefs.getHost(this)
        val port = LanSyncPrefs.getPort(this)
        val pin = LanSyncPrefs.getPin(this)
        lifecycleScope.launch {
            val res = withContext(Dispatchers.IO) {
                LanSyncClient.uploadAudioClip(this@MainActivity, host, port, pin, item.uri, item.fileName)
            }
            res.onSuccess { savedName ->
                Toast.makeText(
                    this@MainActivity,
                    getString(R.string.msg_pc_upload_ok, savedName),
                    Toast.LENGTH_SHORT
                ).show()
            }.onFailure { err ->
                if (!silentIfUnreachable) {
                    Toast.makeText(
                        this@MainActivity,
                        getString(R.string.msg_pc_upload_err, err.message ?: "Bilinmeyen hata"),
                        Toast.LENGTH_LONG
                    ).show()
                }
            }
        }
    }

    private fun showPcSyncDialog() {
        val view = layoutInflater.inflate(R.layout.dialog_pc_sync, null)
        val edtHost = view.findViewById<EditText>(R.id.edtPcHost)
        val edtPort = view.findViewById<EditText>(R.id.edtPcPort)
        val edtPin = view.findViewById<EditText>(R.id.edtPcPin)
        val chkAuto = view.findViewById<CheckBox>(R.id.chkAutoUpload)
        val txtStatus = view.findViewById<TextView>(R.id.txtPcTestStatus)

        edtHost.setText(LanSyncPrefs.getHost(this))
        edtPort.setText(LanSyncPrefs.getPort(this).toString())
        edtPin.setText(LanSyncPrefs.getPin(this))
        chkAuto.isChecked = LanSyncPrefs.isAutoUpload(this)

        val dialog = AlertDialog.Builder(this)
            .setTitle(R.string.dialog_pc_title)
            .setView(view)
            .setPositiveButton(R.string.action_save) { _, _ ->
                val host = edtHost.text.toString().trim()
                val port = edtPort.text.toString().toIntOrNull() ?: 8765
                val pin = edtPin.text.toString().trim()
                LanSyncPrefs.save(this, host, port, pin, chkAuto.isChecked)
                if (activeTab == TAB_PC) loadPcClips()
            }
            .setNeutralButton("Test Et", null)
            .setNegativeButton(R.string.action_cancel, null)
            .create()

        dialog.setOnShowListener {
            dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setOnClickListener {
                val host = edtHost.text.toString().trim()
                val port = edtPort.text.toString().toIntOrNull() ?: 8765
                val pin = edtPin.text.toString().trim()
                if (host.isEmpty() || pin.isEmpty()) {
                    txtStatus.text = "IP ve PIN girin."
                    return@setOnClickListener
                }
                txtStatus.text = "Bağlantı test ediliyor…"
                lifecycleScope.launch {
                    val res = withContext(Dispatchers.IO) { LanSyncClient.ping(host, port, pin) }
                    res.onSuccess { msg -> txtStatus.text = msg }
                        .onFailure { err -> txtStatus.text = "Hata: ${err.message}" }
                }
            }
        }
        dialog.show()
    }

    private fun togglePlayback(item: AudioClipItem) {
        if (playingUri == item.uri) {
            stopPlayback()
            return
        }

        stopPlayback()
        try {
            val player = MediaPlayer().apply {
                setDataSource(this@MainActivity, item.uri)
                setOnCompletionListener { stopPlayback() }
                setOnErrorListener { _, _, _ ->
                    stopPlayback()
                    Toast.makeText(this@MainActivity, getString(R.string.msg_play_error), Toast.LENGTH_SHORT).show()
                    true
                }
                prepare()
                start()
            }
            mediaPlayer = player
            playingUri = item.uri
            adapter.setPlayingUri(item.uri.toString())
        } catch (_: Exception) {
            stopPlayback()
            Toast.makeText(this, getString(R.string.msg_play_error), Toast.LENGTH_SHORT).show()
        }
    }

    private fun stopPlayback() {
        val p = mediaPlayer
        mediaPlayer = null
        playingUri = null
        try { p?.stop() } catch (_: Exception) {}
        try { p?.release() } catch (_: Exception) {}
        adapter.setPlayingUri(null)
    }

    private fun toggleFavorite(item: AudioClipItem) {
        val newFav = !item.isFavorite
        ClipStorage.setFavorite(this, item.fileName, newFav)
        loadClips()
    }

    private fun showRenameDialog(item: AudioClipItem) {
        val input = EditText(this).apply {
            setText(item.displayName)
            setSelection(text.length)
            setPadding(48, 32, 48, 24)
        }
        AlertDialog.Builder(this)
            .setTitle(R.string.dialog_rename_title)
            .setView(input)
            .setPositiveButton(R.string.action_save) { _, _ ->
                val newName = input.text.toString().trim()
                if (newName.isNotEmpty()) {
                    ClipStorage.setDisplayName(this, item.fileName, newName)
                    loadClips()
                }
            }
            .setNegativeButton(R.string.action_cancel, null)
            .show()
    }

    private fun shareClip(item: AudioClipItem) {
        val intent = Intent(Intent.ACTION_SEND).apply {
            type = item.mimeType
            putExtra(Intent.EXTRA_STREAM, item.uri)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        startActivity(Intent.createChooser(intent, getString(R.string.action_share)))
    }

    private fun confirmDelete(item: AudioClipItem) {
        AlertDialog.Builder(this)
            .setTitle(R.string.dialog_delete_title)
            .setMessage(getString(R.string.dialog_delete_msg, item.displayName))
            .setPositiveButton(R.string.action_delete) { _, _ ->
                if (playingUri == item.uri) stopPlayback()
                lifecycleScope.launch {
                    val ok = withContext(Dispatchers.IO) {
                        ClipStorage.deleteClip(this@MainActivity, item)
                    }
                    if (!ok) {
                        Toast.makeText(this@MainActivity, getString(R.string.msg_delete_error), Toast.LENGTH_SHORT).show()
                    }
                    loadClips()
                }
            }
            .setNegativeButton(R.string.action_cancel, null)
            .show()
    }

    private fun showBixbyGuideDialog() {
        AlertDialog.Builder(this)
            .setTitle(R.string.bixby_guide_title)
            .setMessage(R.string.bixby_guide_body)
            .setPositiveButton(R.string.action_open_battery) { _, _ ->
                try {
                    val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                        data = Uri.fromParts("package", packageName, null)
                    }
                    startActivity(intent)
                } catch (_: Exception) {}
            }
            .setNegativeButton(R.string.action_close, null)
            .show()
    }
}
