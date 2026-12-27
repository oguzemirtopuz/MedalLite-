# MedalLite — Launch & Social Media Kit

## X (Twitter) Viral Launch Thread

**Tweet 1 (Hook):**
Medal was eating **1.55 GB of RAM** on my PC just sitting in the background.

So I built my own open-source Windows clip recorder with **.NET 9 WPF + FFmpeg NVENC**.
1080p 60 FPS. Desktop + game audio + mic. Zero Electron bloat.

Meet **MedalLite** 🧵👇

**Tweet 2 (Problem & Unbundled Solution):**
Most clipping tools ship a full Chromium browser, social feed, ads, and login walls just to save the last 30 seconds of gameplay.

MedalLite strips everything down to:
- Global hotkey clip saving (`Alt+F9`) — works in games **and** on the desktop
- Custom duration (5–300s) & lossless `-c copy` MP4 merge
- Instant PNG screenshots (`Alt+F10`)

**Tweet 3 (Tech Stack):**
Under the hood:
- **Zero-copy GPU pipeline:** `ddagrab` (DXGI) → `h264_nvenc`
- **Dual audio mixing:** desktop loopback + microphone via `amix`
- **Rolling `.ts` ring buffer:** old segments auto-overwrite so disk usage stays tiny
- **Native dark WPF gallery:** rename, favorite, filter, search & built-in player

**Tweet 4 (Preview):**
*(Attach `preview.gif` or `preview.mp4` here)*

**Tweet 5 (CTA):**
Open source under MIT license. No accounts, no ads, no telemetry.
Clone & build with `.NET 9` + `FFmpeg`:
https://github.com/oguzemirtopuz/MedalLite-

---

## LinkedIn Launch Post

Most modern desktop apps solve a simple problem by shipping a 1.5 GB Chromium browser in the background. While auditing my Windows 10 gaming setup, I noticed my clipping app alone was consuming ~1.55 GB of RAM across 5 processes.

I decided to build **MedalLite**, a lightweight open-source alternative engineered with **.NET 9 WPF** and a **zero-copy FFmpeg (`ddagrab` + `h264_nvenc`)** ring buffer.

What it focuses on:
• **1080p 60 FPS recording** using the GPU's hardware encoder with minimal CPU overhead
• **Works everywhere** — capture both fullscreen games and regular desktop sessions
• **Dual audio mixing** (system audio + microphone)
• **Clean native gallery** for instant playback, renaming, favorites, search, and screenshots
• **Zero ads, zero login walls, zero Electron bloat**

Repo (MIT Licensed): https://github.com/oguzemirtopuz/MedalLite-

#dotnet #wpf #ffmpeg #opensource #gamedev #softwareengineering

---

## ProductHunt / IndieHackers Copy

- **Tagline (<=60 chars):** Lightweight 1080p60 game & desktop clipper in .NET + FFmpeg
- **Pitch (<=260 chars):** Tired of Electron clipping apps eating 1.5 GB of RAM? MedalLite is a free, open-source Windows recorder using .NET 9 WPF and zero-copy FFmpeg NVENC to save 1080p 60 FPS clips and screenshots with custom hotkeys, mic mixing, favorites, and a sleek dark gallery.
- **Maker's Comment:** I built MedalLite after auditing my own PC and seeing my clipping software use over 1.5 GB of RAM just to stay ready in the background. By dropping Electron in favor of native WPF and offloading encoding to `ddagrab` + `h264_nvenc`, MedalLite keeps only the features players actually use: custom-duration replay clips (works on desktop too), screenshots, renaming, favorites, and clean playback — all stored locally on your own drive.
