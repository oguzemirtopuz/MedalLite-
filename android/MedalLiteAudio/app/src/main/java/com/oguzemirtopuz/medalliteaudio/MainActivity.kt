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
import android.widget.EditText
import android.widget.Toast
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
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var adapter: ClipsAdapter

    private var allClips: List<AudioClipItem> = emptyList()
    private var showFavoritesOnly = false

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
            onShare = ::shareClip,
            onDelete = ::confirmDelete
        )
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

        // Filtreler (Tümü / Favoriler)
        binding.chipFilterAll.setOnClickListener {
            showFavoritesOnly = false
            applyFilter()
        }
        binding.chipFilterFav.setOnClickListener {
            showFavoritesOnly = true
            applyFilter()
        }

        // Bixby / Pil rehberi
        binding.btnBixbyGuide.setOnClickListener { showBixbyGuideDialog() }
    }

    private fun observeService() {
        lifecycleScope.launch {
            AudioRingBufferService.state.collect { renderServiceState(it) }
        }
        lifecycleScope.launch {
            AudioRingBufferService.clipSavedEvent.collect { loadClips() }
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

    private fun loadClips() {
        lifecycleScope.launch {
            val loaded = withContext(Dispatchers.IO) {
                ClipStorage.listClips(this@MainActivity)
            }
            allClips = loaded
            applyFilter()
        }
    }

    private fun applyFilter() {
        val filtered = if (showFavoritesOnly) allClips.filter { it.isFavorite } else allClips
        adapter.submitList(filtered, playingUri?.toString())
        binding.txtEmpty.visibility = if (filtered.isEmpty()) View.VISIBLE else View.GONE
        binding.txtEmpty.text = if (showFavoritesOnly) {
            getString(R.string.empty_favorites)
        } else {
            getString(R.string.empty_clips)
        }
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
