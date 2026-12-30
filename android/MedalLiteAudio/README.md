# MedalLite Audio (Android)

A lightweight, low-RAM, **audio-only** circular ring-buffer clip recorder for Android.  
Trigger instant saves of the last 15 / 30 / 60 / 120 seconds of microphone audio using the Samsung **Bixby / Side Key** without opening the app.

## Features

- **In-Memory Ring Buffer (`AudioRingBufferService`):** Continuously records via `AudioRecord` into a fixed-size circular buffer (48 kHz 16-bit mono, 30s ≈ **2.88 MB RAM**).
- **Two Output Formats:**
  - **M4A (AAC-LC):** Compact files via `MediaCodec` + `MediaMuxer` (automatically falls back to WAV if encoding fails).
  - **WAV (PCM):** Instant 0 ms write with standard 44-byte RIFF/WAVE header.
- **Storage Location:** `Music/MedalLiteAudio/` via `MediaStore` (no legacy storage permission required).
- **Bixby / Side Key Trigger (`SaveClipActivity`):** Transparent, `noHistory`, `excludeFromRecents` activity that dispatches `ACTION_SAVE_CLIP` and confirms with a short double haptic pulse.
- **Clip Manager (`MainActivity`):** Play/stop, rename, ★ favorite & filter, share, and delete clips.
- **PC LAN Sync (No Extra Apps):** Connects directly to Windows `MedalLite` over local Ethernet/Wi-Fi (`http://<pc-ip>:8765`, PIN-protected) to stream PC clips and upload phone audio clips to `TelefonSes/`.

## Setup & Samsung Bixby / Side Key Mapping

1. Install the APK (`app/build/outputs/apk/debug/app-debug.apk`).
2. Open **MedalLite Audio**, grant **Microphone** and (Android 13+) **Notifications** permissions, then tap **Start**.
3. Open the in-app **Bixby** guide and set **Battery → Unrestricted** so Android does not kill the background service.
4. Open **Samsung Settings → Modes and Routines** (or **Good Lock → RegiStar → Side-Key action**):
   - **Trigger:** Press & hold or double-press the Side / Bixby key.
   - **Action:** *Open app* → select the **Klip Al** shortcut (`SaveClipActivity`).
5. Pressing the key saves the buffered audio clip silently in the background with a short double vibration.

### Manual Intent / Automation (Tasker, MacroDroid, etc.)

```text
Action:    com.oguzemirtopuz.medalliteaudio.ACTION_SAVE_CLIP
Component: com.oguzemirtopuz.medalliteaudio/.SaveClipActivity
```

## Build & Unit Tests

Requirements: **JDK 17**, **Android SDK Platform 34** (`build-tools;34.0.0`).

```powershell
cd android\MedalLiteAudio
.\gradlew.bat testDebugUnitTest lintDebug assembleDebug
```

Debug APK output: `app\build\outputs\apk\debug\app-debug.apk`
