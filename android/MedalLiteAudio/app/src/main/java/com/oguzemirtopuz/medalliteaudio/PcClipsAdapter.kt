package com.oguzemirtopuz.medalliteaudio

import android.view.LayoutInflater
import android.view.ViewGroup
import androidx.recyclerview.widget.RecyclerView
import com.oguzemirtopuz.medalliteaudio.databinding.ItemPcClipBinding
import com.oguzemirtopuz.medalliteaudio.sync.PcClipItem
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class PcClipsAdapter(
    private val onOpen: (PcClipItem) -> Unit
) : RecyclerView.Adapter<PcClipsAdapter.PcClipViewHolder>() {

    private val items = mutableListOf<PcClipItem>()
    private val dateFmt = SimpleDateFormat("dd.MM.yyyy HH:mm", Locale("tr", "TR"))

    fun submitList(newItems: List<PcClipItem>) {
        items.clear()
        items.addAll(newItems)
        notifyDataSetChanged()
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): PcClipViewHolder {
        val binding = ItemPcClipBinding.inflate(LayoutInflater.from(parent.context), parent, false)
        return PcClipViewHolder(binding)
    }

    override fun onBindViewHolder(holder: PcClipViewHolder, position: Int) {
        holder.bind(items[position])
    }

    override fun getItemCount(): Int = items.size

    inner class PcClipViewHolder(private val binding: ItemPcClipBinding) :
        RecyclerView.ViewHolder(binding.root) {

        fun bind(item: PcClipItem) {
            binding.txtTitle.text = item.name.substringBeforeLast('.')
            binding.txtBadge.text = item.formatBadge
            val dateStr = dateFmt.format(Date(item.createdAtSec * 1000L))
            binding.txtMeta.text = "$dateStr  •  ${item.formattedSize()}"
            binding.btnOpen.text = if (item.isVideo) "▶ İzle" else "Aç"
            binding.btnOpen.setOnClickListener { onOpen(item) }
            binding.root.setOnClickListener { onOpen(item) }
        }
    }
}
