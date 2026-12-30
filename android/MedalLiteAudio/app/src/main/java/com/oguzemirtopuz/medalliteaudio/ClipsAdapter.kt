package com.oguzemirtopuz.medalliteaudio

import android.view.LayoutInflater
import android.view.ViewGroup
import androidx.core.content.ContextCompat
import androidx.recyclerview.widget.RecyclerView
import com.oguzemirtopuz.medalliteaudio.audio.AudioClipItem
import com.oguzemirtopuz.medalliteaudio.databinding.ItemClipBinding
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class ClipsAdapter(
    private val onPlayToggle: (AudioClipItem) -> Unit,
    private val onFavoriteToggle: (AudioClipItem) -> Unit,
    private val onRename: (AudioClipItem) -> Unit,
    private val onUploadPc: (AudioClipItem) -> Unit,
    private val onShare: (AudioClipItem) -> Unit,
    private val onDelete: (AudioClipItem) -> Unit
) : RecyclerView.Adapter<ClipsAdapter.ClipViewHolder>() {

    private val items = mutableListOf<AudioClipItem>()
    private var playingUriString: String? = null
    private val dateFmt = SimpleDateFormat("dd.MM.yyyy HH:mm", Locale("tr", "TR"))

    fun submitList(newItems: List<AudioClipItem>, activePlayingUri: String?) {
        items.clear()
        items.addAll(newItems)
        playingUriString = activePlayingUri
        notifyDataSetChanged()
    }

    fun setPlayingUri(uriString: String?) {
        playingUriString = uriString
        notifyDataSetChanged()
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): ClipViewHolder {
        val binding = ItemClipBinding.inflate(LayoutInflater.from(parent.context), parent, false)
        return ClipViewHolder(binding)
    }

    override fun onBindViewHolder(holder: ClipViewHolder, position: Int) {
        holder.bind(items[position])
    }

    override fun getItemCount(): Int = items.size

    inner class ClipViewHolder(private val binding: ItemClipBinding) :
        RecyclerView.ViewHolder(binding.root) {

        fun bind(item: AudioClipItem) {
            val ctx = binding.root.context
            val isPlaying = playingUriString == item.uri.toString()

            binding.txtTitle.text = item.displayName
            val dateStr = dateFmt.format(Date(item.createdAtSec * 1000L))
            binding.txtMeta.text = "$dateStr  •  ${item.formattedDuration()}  •  ${item.formattedSize()}"
            binding.txtBadge.text = item.formatBadge

            binding.btnPlay.text = if (isPlaying) "■" else "▶"
            binding.btnFavorite.text = if (item.isFavorite) "★" else "☆"
            binding.btnFavorite.setTextColor(
                ContextCompat.getColor(
                    ctx,
                    if (item.isFavorite) R.color.accent_gold else R.color.text_muted
                )
            )
            binding.cardRoot.strokeColor = ContextCompat.getColor(
                ctx,
                if (isPlaying) R.color.accent_gold else R.color.border_subtle
            )

            binding.btnPlay.setOnClickListener { onPlayToggle(item) }
            binding.btnFavorite.setOnClickListener { onFavoriteToggle(item) }
            binding.btnRename.setOnClickListener { onRename(item) }
            binding.btnUploadPc.setOnClickListener { onUploadPc(item) }
            binding.btnShare.setOnClickListener { onShare(item) }
            binding.btnDelete.setOnClickListener { onDelete(item) }
        }
    }
}
