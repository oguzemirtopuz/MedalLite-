<div align="center">

# RealMedal

**Lightweight, zero-bloat Windows game & desktop clip recorder powered by .NET 9 WPF and FFmpeg NVENC.**

[![.NET](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![FFmpeg](https://img.shields.io/badge/FFmpeg-NVENC%20H.264-007808?logo=ffmpeg&logoColor=white)](https://ffmpeg.org/)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?logo=windows&logoColor=white)]()
[![License](https://img.shields.io/badge/License-MIT-F59E0B.svg)](LICENSE)

<img src="preview.gif" width="850" alt="RealMedal Preview" />

</div>

---

## Why RealMedal?

Popular clipping apps built on Electron can easily consume **1.3–1.6 GB of RAM** in the background due to Chromium UI processes, social feeds, and overlays.

**RealMedal** keeps only what matters: a native Windows app that captures **1080p 60 FPS** gameplay **or desktop activity** using your GPU's hardware encoder (`h264_nvenc`), stores a rolling ring buffer on disk, and lets you browse, rename, favorite, and watch clips in a clean dark interface — with **zero ads, zero accounts, and zero telemetry**.

---

## Feature Matrix

| Feature | RealMedal | Typical Electron Clippers |
| :--- | :---: | :---: |
| **Background RAM Footprint** | ~80–200 MB | 1.3–1.6 GB+ |
| **Desktop & Non-Game Capture (`ddagrab`)** | ✅ | Partial / Paid |
| **1080p 60 FPS NVENC Ring Buffer** | ✅ | ✅ |
| **Custom Hotkeys (Clip & Screenshot)** | ✅ | ✅ |
| **Configurable Clip Duration (5–300s)** | ✅ | Limited |
| **Desktop Audio + Microphone Mixing** | ✅ | ✅ |
| **Built-in Dark Gallery, Rename & Favorites** | ✅ | ✅ |
| **System Tray Background Mode** | ✅ | ✅ |
| **Ads / Telemetry / Login Required** | ❌ None | Often Required |

---

## Architecture Pipeline

```text
+-----------------------------------------------------------------------+
|  Global Hotkeys (Win32 RegisterHotKey) — Games & Desktop              |
|    Alt + F9  -> Save Last N Seconds    |    Alt + F10 -> Screenshot   |
+-----------------------------------------------------------------------+
                                   |
                                   v
+-----------------------------------------------------------------------+
|  FFmpeg Background Ring Buffer (Zero-Copy GPU Pipeline)               |
|    Video: ddagrab (DXGI, 1080p 60 FPS) -> h264_nvenc (preset p1 ull)  |
|    Audio: virtual-audio-capturer + Microphone -> amix -> AAC 160k     |
|    Output: D:\Klipler\.buffer\seg_%05d.ts (auto-wrapping segments)    |
+-----------------------------------------------------------------------+
                                   |
                                   v
+-----------------------------------------------------------------------+
|  Lossless Instant Merge & Metadata Store                              |
|    ffmpeg -f concat -c copy -movflags +faststart -> Klip_*.mp4        |
|    Thumbnails: .thumbs\*.jpg   |   Names/Favorites: metadata.json     |
+-----------------------------------------------------------------------+
                                   |
                                   v
+-----------------------------------------------------------------------+
|  Native .NET 9 WPF Dark UI (Closes cleanly to System Tray)            |
|    Gallery  •  Filters (All/Favorites/Clips/SS)  •  Video Player      |
+-----------------------------------------------------------------------+
```

---

## Requirements

- **Windows 10 / 11 (x64)**
- **NVIDIA GPU** supporting `h264_nvenc` (tested on GTX 1050 Ti)
- **[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)** (to build from source)
- **[FFmpeg](https://ffmpeg.org/)** installed at `C:\ffmpeg\bin\ffmpeg.exe` (with `ddagrab`, `h264_nvenc`, and `dshow` support)

---

## Quick Start

```powershell
# 1. Clone the repository
git clone https://github.com/oguzemirtopuz/MedalLite-.git
cd MedalLite-

# 2. Build Release binary
dotnet build RealMedal.csproj -c Release

# 3. Run RealMedal
.\bin\Release\net9.0-windows\RealMedal.exe
```

### Default Hotkeys (Customizable in Settings)

| Action | Default Hotkey | Output |
| :--- | :--- | :--- |
| Save Replay Clip (default 30s) | `Alt + F9` | `D:\Klipler\Klip_yyyy-MM-dd_HH-mm-ss.mp4` |
| Take Screenshot | `Alt + F10` | `D:\Klipler\SS_yyyy-MM-dd_HH-mm-ss.png` |

> Closing the main window minimizes RealMedal to the **System Tray** so background recording stays active. Right-click the tray icon and choose **Çıkış** to exit completely.

---

## Author

**Oğuz Emir Topuz**  
GitHub: [@oguzemirtopuz](https://github.com/oguzemirtopuz)

Licensed under the [MIT License](LICENSE).
