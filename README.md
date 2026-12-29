# LumaDesk

**English** | [Português (BR)](README.pt-BR.md)

**Turn your Android tablet, iPhone, or iPad into an ultra-low-latency extended second display for Windows, macOS, or Linux — 100% Zero-Admin.**

[![Windows Build](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml)
[![Linux & macOS Build](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml)
[![Android Build](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml)
[![iOS & iPadOS Build](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-22D3EE.svg)](LICENSE)

---

## Supported Platforms

| Platform | Role | Engine & Capabilities |
| --- | --- | --- |
| **Windows 10/11 (x64)** | Sender (PC) | Portable Zero-Admin (`asInvoker`) • DXGI GPU Zero-Copy + Media Foundation (QSV / NVENC / AMF) • WASAPI Audio • Windows Ink & Multi-Touch |
| **macOS (Apple Silicon & Intel)** | Sender (PC) | Avalonia UI • VideoToolbox Hardware H.264 / HEVC • CoreGraphics Input |
| **Linux (x64)** | Sender (PC) | Avalonia UI • NVENC / QSV / x264 • X11 / XTest Input |
| **Android (Tablets & Phones)** | Receiver | Jetpack Compose • Low-Latency MediaCodec (H.264 / HEVC) • Stylus & Multi-Touch • In-App APK Auto-Update |
| **iPhone & iPad (iOS/iPadOS 16+)** | Receiver | SwiftUI • VideoToolbox Hardware H.264 / HEVC • Multi-Touch & Apple Pencil |

---

## Why LumaDesk?

Most second-monitor apps require **Administrator privileges** on Windows to install virtual display drivers (`IddCx`), background services, or inbound firewall rules — which makes them unusable on locked-down corporate laptops.

**LumaDesk** inverts the architecture: your **tablet / iPad / iPhone acts as the server**, while your **PC only opens outbound connections** (`asInvoker`). It runs as a portable **100% Zero-Admin** executable, secured by **6-digit PIN pairing (HMAC-SHA256)** remembered after the first connection, with built-in **GitHub Releases auto-update**.

---

## Key Features

- **100% Zero-Admin on Windows:** portable `LumaDesk.exe` (`asInvoker` + `PerMonitorV2` DPI aware), no installer, no kernel drivers, no firewall prompts, plus optional Zero-Admin Start with Windows (`HKCU\...\Run`).
- **Secure PIN Pairing (HMAC-SHA256):** 6-digit PIN on first connection (never sent in plaintext), saved trusted secret so subsequent connections connect automatically without re-entering a PIN, per-session media token, and authenticated UDP peer filtering.
- **Bidirectional Auto-Discovery (PC ↔ Tablet):** the PC discovers tablets/iPads on Wi-Fi or USB-C (UDP + TCP `WHOIS` fallback), and the tablet lists PCs on the network with a direct **Connect** button.
- **GPU Zero-Copy Video Engine (`DXGI-HW` / `VideoToolbox`):** event-driven GPU capture in **HEVC (H.265)** or **H.264**, up to 60/90/120 FPS, native cursor compositing, and automatic fallback.
- **Full Native Input (`:47999`):** Multi-Touch, Trackpad, Stylus (Windows Ink / Apple Pencil with pressure & tilt), hardware keyboard, and automatic/manual Windows Touch Keyboard trigger on tap.
- **Built-In Auto-Updater:** checks GitHub Releases automatically and performs in-place updates on Windows (Zero-Admin), Linux, macOS, and Android.
- **Multi-Language UI:** auto-detects system language (defaults to English) with instant switching between **English**, **Português**, **Español**, **Français**, **Deutsch**, **中文**, and **日本語**.
- **Minimalist *Dark Obsidian* UI:** clean, responsive layout with auto-scroll and keep-screen-awake on Android/iOS while connected.

---

## Download & Quick Start

### 1. Download (GitHub Releases)
Get the latest build from [**Releases**](https://github.com/thunflan/lumadesk/releases/latest):
- **Windows:** `LumaDesk-portable-win64.zip` (or `LumaDesk.exe`)
- **macOS:** `LumaDesk-macos-arm64.tar.gz` (Apple Silicon) or `LumaDesk-macos-x64.tar.gz` (Intel)
- **Linux:** `LumaDesk-linux-x64.tar.gz`
- **Android:** `LumaDesk-android.apk`
- **iPhone / iPad:** `LumaDesk-iOS-unsigned.ipa` (install via AltStore, SideStore, Sideloadly, or sign in Xcode)

### 2. Connect via USB-C Cable (Recommended — lowest latency, no ADB required)
1. Plug your tablet into your computer with a **USB-C** cable.
2. On your tablet, enable **Settings → Network → USB Tethering**.
3. Open **LumaDesk** on your tablet and run **`LumaDesk.exe`** (or macOS/Linux app) on your PC.
4. Your tablet appears automatically with the **`USB-C`** badge — click **Connect now** and enter the 6-digit PIN on the first connection.

*(Also works automatically over the same **Wi-Fi** network or by entering the **manual IP**.)*

### 3. Pro Tip: Real 2nd Monitor Without Admin Rights (Corporate Laptops)
Since virtual display drivers require Admin privileges on Windows, plug a tiny **HDMI Dummy Plug** (or USB-C → HDMI Dummy adapter) into your laptop. Windows immediately detects a real second monitor with zero drivers.
- **Audio Tip:** select the HDMI Dummy audio device under `⚙ → Audio Output` in LumaDesk to route sound exclusively to your tablet.

---

## Building from Source

### Windows Sender (.NET 8 / WPF)
```bash
dotnet test windows-sender/tests/LumaDesk.Tests.csproj -c Release
dotnet publish windows-sender/LumaDesk.csproj -c Release -r win-x64 --self-contained true -o publish/
```

### Linux & macOS Sender (.NET 8 / Avalonia UI)
```bash
dotnet build desktop-sender/LumaDesk.Desktop.csproj -c Release
```

### Android Receiver (Kotlin / Jetpack Compose)
```bash
gradle testDebugUnitTest assembleDebug
```

### iPhone & iPad Receiver (SwiftUI / VideoToolbox)
```bash
cd ios-receiver && xcodegen generate && open LumaDesk.xcodeproj
```

---

## Network Ports

| Port | Protocol | Purpose |
| --- | --- | --- |
| `47989` | TCP | Media channel (`LumaFrame v1`: session auth, config, SPS/PPS/VPS, IDR keyframes, TCP video fallback, and PCM audio) |
| `47997` | UDP | Bidirectional LAN / USB-C auto-discovery |
| `47998` | UDP | P-frame video packets with **XOR FEC** error recovery |
| `47999` | TCP | Bidirectional control, HMAC-SHA256 PIN pairing, live settings sync, touch, stylus, and keyboard |

---

## Credits, References & Licenses

**LumaDesk** is licensed under the [**MIT License**](LICENSE).

This project builds upon open community knowledge and outstanding open-source libraries. See full attributions and licenses in [**`THIRD_PARTY_NOTICES.md`**](THIRD_PARTY_NOTICES.md):

- **[Sunshine](https://github.com/LizardByte/Sunshine)** *(GPL-3.0)* — Architectural reference for event-driven DXGI Desktop Duplication, GPU zero-copy NV12 encoding with Media Foundation, and port conventions.
- **[Moonlight Android](https://github.com/moonlight-stream/moonlight-android)** *(GPL-3.0)* — Architectural reference for low-latency hardware `MediaCodec`/Codec2 selection, `Choreographer` frame pacing, and UDP + FEC streaming.
- **[spacedesk](https://www.spacedesk.net/)** — UX reference for extended displays, resilient TCP fallback, and connection-loss tolerance.
- **[Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows)** *(MIT)* — .NET bindings for Direct3D 11, DXGI, and Media Foundation.
- **[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)** *(MIT)* — Cross-platform UI framework for Linux and macOS.
- **[NAudio](https://github.com/naudio/NAudio)** *(MIT)* — Windows WASAPI Loopback audio capture.
- **[FFmpeg](https://ffmpeg.org/)** *(LGPL/GPL)* — Optional fallback capture/encoding backend.
- **[Jetpack Compose / AndroidX](https://developer.android.com/jetpack/compose)** *(Apache-2.0)* & **[Kotlin Coroutines](https://github.com/JetBrains/kotlin)** *(Apache-2.0)* — Android receiver foundation.

---

## Contributing

Issues, ideas, and Pull Requests are welcome! If LumaDesk helped you turn your tablet or iPad into a second monitor without Administrator privileges, consider giving the repository a ⭐.
