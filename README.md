<div align="center">

[![Latest Release](https://img.shields.io/github/v/release/oguzemirtopuz/MedalLite-?style=for-the-badge&color=F59E0B&label=LATEST%20RELEASE)](https://github.com/oguzemirtopuz/MedalLite-/releases/latest)
[![.NET 9 WPF](https://img.shields.io/badge/.NET-9.0_WPF-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![FFmpeg NVENC](https://img.shields.io/badge/FFmpeg-NVENC_H.264-007800?style=for-the-badge&logo=ffmpeg&logoColor=white)](https://ffmpeg.org/)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11-0078D6?style=for-the-badge&logo=windows&logoColor=white)](#)
[![Zero Bloat](https://img.shields.io/badge/RAM-Low_Footprint-brightgreen?style=for-the-badge)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-green?style=for-the-badge)](LICENSE)

<h1>🎬 MedalLite</h1>
<h3>Clip the last 30 seconds at 1080p 60 FPS — without feeding 1.5 GB of RAM to Electron.</h3>

<p><em>.NET 9 WPF · Zero-copy FFmpeg NVENC · Desktop &amp; game capture · Dual audio mixing · Instant screenshots</em></p>

</div>

<div align="center">
  <img src="preview.gif?v=3" alt="MedalLite Project Preview" width="100%" />
</div>

---

## 🎯 What Problem Does This Solve?

Modern clipping apps solve a simple problem by shipping an entire Chromium browser in the background. Social feeds, overlays, login walls, and ad modules easily consume **1.3–1.6 GB of RAM** across half a dozen processes — even when you are not playing a game.

On a 16 GB gaming PC, that background bloat eats into VRAM/RAM headroom and hurts frame-time stability.

**MedalLite** strips everything back to the essentials:

1. **Zero-Copy GPU Pipeline (`ddagrab` → `h264_nvenc`):** Captures fullscreen games **and** regular desktop activity directly via Windows Desktop Duplication and encodes on your NVIDIA GPU's dedicated NVENC chip.
2. **Rolling `.ts` Ring Buffer + Lossless Merge (`-c copy`):** Continuously overwrites tiny segments in a local buffer folder. Pressing your hotkey stitches the last *N* seconds into a ready-to-watch `.mp4` instantly with zero re-encoding.
3. **Native .NET 9 WPF Dark Gallery:** Watch, rename, favorite, filter, search, and delete clips or screenshots — and close cleanly to the System Tray when you're done.

---

## 👥 Who This Is For

- **Players on 8–16 GB RAM PCs** who want smooth replay clipping without Electron memory overhead
- **Creators & friends** who also want to clip **desktop moments**, tutorials, or bugs outside of games
- **Minimalists** who dislike ads, forced accounts, cloud upsells, and telemetry
- **Developers** looking for a clean, zero-NuGet C# / WPF + FFmpeg NVENC reference project

---

## 🔥 Feature Matrix

| Feature | MedalLite | Typical Electron Clippers |
| :--- | :---: | :---: |
| **Background RAM Footprint** | **~80–200 MB** | 1.3–1.6 GB+ |
| **1080p 60 FPS NVENC Ring Buffer** | ✅ | ✅ |
| **Desktop & Non-Game Capture (`ddagrab`)** | ✅ | Partial / Paid |
| **Custom Hotkeys (Clip & Screenshot)** | ✅ | ✅ |
| **Configurable Clip Duration (5–300s)** | ✅ | Limited |
| **Desktop Audio + Microphone Mixing** | ✅ | ✅ |
| **Dark Gallery, Rename & Favorites** | ✅ | ✅ |
| **System Tray Background Mode** | ✅ | ✅ |
| **Ads / Telemetry / Login Required** | ❌ None | Often Required |

---

## ⚡ Key Benefits

- **Fraction of the RAM:** Native WPF replaces Chromium, freeing over **1 GB of RAM** for your games.
- **Works anywhere:** Press your hotkey inside a game **or** on the desktop — no game-process detection required.
- **Dual audio baked in:** Mixes game/desktop audio loopback (`virtual-audio-capturer`) with your microphone in real time.
- **Zero quality loss on save:** Segments are stitched with FFmpeg `-c copy -movflags +faststart` in milliseconds.
- **Instant PNG screenshots:** Dedicated hotkey captures full-screen PNGs via GDI with no extra process startup delay.
- **Your files, your drive:** Everything stays locally in `D:\Klipler` (configurable) with simple `metadata.json` storage.

---

## 🛠️ Technical Architecture

```
MedalLite/
├── App.xaml / App.xaml.cs         # Dark theme resources & tray-safe shutdown mode
├── MainWindow.xaml(.cs)           # Gallery UI, filters, player, rename/favorite, tray icon
├── SettingsWindow.xaml(.cs)       # Duration, FPS, bitrate, hotkeys & audio device selector
├── Models/
│   ├── AppConfig.cs               # Persistent JSON config (%APPDATA%\MedalLite\config.json)
│   └── ClipItem.cs                # Observable clip/screenshot item model
└── Services/
    ├── FFmpegService.cs           # ddagrab + h264_nvenc ring buffer, concat, thumbs, screenshots
    ├── GlobalHotkeyService.cs     # Win32 RegisterHotKey hook (works in-game & on desktop)
    ├── MetadataStore.cs           # Local JSON store for custom titles & favorite flags
    ├── SoundService.cs            # Clip chime & screenshot shutter sound effects
    └── StartupService.cs          # Optional run-on-Windows-startup toggle (HKCU Run)
```

```mermaid
graph TD
    HK[Global Hotkeys: Alt+F9 / Alt+F10] --> APP[MedalLite WPF Core]
    REC[FFmpeg: ddagrab + NVENC] --> BUF[.buffer/seg_%05d.ts]
    AUD[Desktop Audio + Mic amix] --> REC
    APP -->|Clip Hotkey| MERGE[FFmpeg concat -c copy]
    BUF --> MERGE
    MERGE --> MP4[D:/Klipler/Klip_*.mp4]
    MERGE --> THUMB[.thumbs/*.jpg]
    APP -->|SS Hotkey| PNG[D:/Klipler/SS_*.png]
    MP4 & PNG --> UI[Dark Gallery + Built-in Player]
    UI --> META[metadata.json: Names & Favorites]
```

**Tech Stack:**
- **Desktop UI:** C# · .NET 9 · WPF · Windows Forms `NotifyIcon` *(zero external NuGet packages)*
- **Capture & Encoding:** FFmpeg (`ddagrab`, `h264_nvenc`, `dshow`, `amix`, `segment`)
- **Storage:** Local MP4/PNG files + lightweight JSON metadata

---

## 🚀 Setup & Run

### Prerequisites
- **Windows 10 / 11 (x64)**
- **NVIDIA GPU** with `h264_nvenc` support (tested on GTX 1050 Ti)
- **[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)**
- **[FFmpeg](https://ffmpeg.org/)** installed at `C:\ffmpeg\bin\ffmpeg.exe` (with `ddagrab`, `h264_nvenc`, and `dshow`)

### Build & Launch

```powershell
# 1. Clone the repository
git clone https://github.com/oguzemirtopuz/MedalLite-.git
cd MedalLite-

# 2. Build Release binary
dotnet build MedalLite.csproj -c Release

# 3. Launch MedalLite
.\bin\Release\net9.0-windows\MedalLite.exe
```

### Default Hotkeys (Customizable in Settings)

| Action | Default Hotkey | Output |
| :--- | :--- | :--- |
| Save Replay Clip (default 30s) | `Alt + F9` | `D:\Klipler\Klip_yyyy-MM-dd_HH-mm-ss.mp4` |
| Take Screenshot | `Alt + F10` | `D:\Klipler\SS_yyyy-MM-dd_HH-mm-ss.png` |

> Closing the main window minimizes **MedalLite** to the **System Tray** so recording stays active in the background. Right-click the tray icon and click **Çıkış** to exit completely.

---

## 🗺️ Roadmap

- [ ] Bilingual `TR | EN` UI toggle
- [ ] Optional per-application / single-window capture selector
- [ ] Simple clip trimmer (in/out slider with FFmpeg `-c copy`)
- [ ] One-click Windows startup toggle in Settings
- [ ] Portable single-file self-contained release build

---

## 👨‍💻 Author

**Oğuz Emir Topuz**  
- GitHub: [@oguzemirtopuz](https://github.com/oguzemirtopuz)
- Portfolio: [oguzemirtopuz.github.io](https://oguzemirtopuz.github.io/)

Licensed under the [MIT License](LICENSE).
