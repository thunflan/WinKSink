# LumaDesk

**Transforme seu tablet Android, iPhone ou iPad em um 2º monitor estendido de ultra-baixa latência para Windows, macOS ou Linux — 100% Zero-ADM.**

> *Turn your Android tablet, iPhone, or iPad into an ultra-low-latency extended second monitor for Windows, macOS, or Linux — 100% Zero-Admin (no UAC, no drivers, no firewall prompts).*

[![Windows Build](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml)
[![Linux & macOS Build](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml)
[![Android Build](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml)
[![iOS & iPadOS Build](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-22D3EE.svg)](LICENSE)

---

## Plataformas Suportadas

| Plataforma | Papel | Tecnologia |
| --- | --- | --- |
| **Windows 10/11 (x64)** | Emissor (PC) | Portátil Zero-ADM • DXGI GPU Zero-Copy + Media Foundation (QSV/NVENC/AMF) • WASAPI Audio • Windows Ink & Multi-Touch |
| **macOS (Apple Silicon & Intel)** | Emissor (PC) | Avalonia UI • VideoToolbox Hardware H.264/HEVC • CoreGraphics Input |
| **Linux (x64)** | Emissor (PC) | Avalonia UI • NVENC / QSV / x264 • X11/XTest Input |
| **Android (Tablets & Celulares)** | Receptor | Jetpack Compose • MediaCodec Low-Latency (H.264/HEVC) • Stylus & Multi-Touch • Auto-Update APK |
| **iPhone & iPad (iOS/iPadOS 16+)** | Receptor | SwiftUI • VideoToolbox Hardware H.264/HEVC • Multi-Touch & Apple Pencil |

---

## Por que o LumaDesk?

A maioria das soluções de 2º monitor exige privilégios de Administrador no Windows para instalar drivers virtuais (`IddCx`), serviços do sistema ou regras de firewall — o que impede o uso em notebooks corporativos.

O **LumaDesk** inverte a arquitetura: o **tablet/iPad/iPhone atua como servidor** e o **PC apenas inicia conexões de saída** (`asInvoker`), rodando como um executável portátil **100% Zero-ADM**, protegido por **pareamento via PIN de 6 dígitos (HMAC-SHA256)** salvo após a primeira conexão e com **auto-atualização** integrada via GitHub Releases.

---

## Principais Recursos

- **100% Zero-ADM no Windows:** executável portátil `LumaDesk.exe` (`asInvoker` + `PerMonitorV2` DPI aware), sem instalador, sem driver, sem alerta de firewall e com opção de iniciar junto com o Windows (`HKCU\...\Run`).
- **Segurança & Pareamento por PIN (HMAC-SHA256):** PIN de 6 dígitos na primeira conexão (nunca trafega em texto puro), segredo salvo para conexões seguintes sem pedir PIN, token de sessão obrigatório no canal de mídia e filtro de IP autenticado no UDP.
- **Conexão Bidirecional (PC ↔ Tablet):** o PC encontra os tablets/iPads na rede (UDP + fallback TCP `WHOIS`) e o tablet também lista os PCs na rede com botão **Conectar** direto.
- **Motor Nativo GPU Zero-Copy (`DXGI-HW` / `VideoToolbox`):** captura orientada a eventos na GPU em **HEVC (H.265)** ou **H.264**, 60/90/120 FPS, cursor nativo e fallback automático.
- **Entrada Nativa Completa (`:47999`):** Multi-Touch, Trackpad, Caneta Stylus (Windows Ink / Apple Pencil com pressão e inclinação), teclado físico ABNT2 e abertura automática/manual do teclado virtual do Windows ao tocar.
- **Auto-Update Integrado:** verifica novas releases no GitHub e atualiza automaticamente no Windows (Zero-ADM), Linux, macOS e Android.
- **Visual *Dark Obsidian* Minimalista:** interface limpa, responsiva com rolagem automática e tela sempre acesa no Android/iOS enquanto conectado.

---

## Como Baixar e Usar

### 1. Download (GitHub Releases)
Baixe a versão mais recente na página [**Releases**](https://github.com/thunflan/lumadesk/releases/latest):
- **Windows:** `LumaDesk-portable-win64.zip` (ou `LumaDesk.exe`)
- **macOS:** `LumaDesk-macos-arm64.tar.gz` (Apple Silicon) ou `LumaDesk-macos-x64.tar.gz` (Intel)
- **Linux:** `LumaDesk-linux-x64.tar.gz`
- **Android:** `LumaDesk-android.apk`
- **iPhone / iPad:** `LumaDesk-iOS-unsigned.ipa` (instale via AltStore, SideStore, Sideloadly ou assine no Xcode)

### 2. Conexão via Cabo USB-C (Recomendado — menor latência, sem ADB)
1. Conecte o tablet ao computador com um cabo **USB-C**.
2. No tablet, ative **Configurações → Rede → Ancoragem USB (USB Tethering)**.
3. Abra o **LumaDesk** no tablet e execute o **`LumaDesk.exe`** no Windows.
4. O tablet aparecerá automaticamente com o selo **`USB-C`** — clique em **Conectar agora**.

*(Também funciona automaticamente na mesma rede **Wi-Fi** ou via **IP manual**.)*

### 3. Dica para 2º Monitor Real sem ADM (Notebooks Corporativos)
Como drivers de monitor virtual exigem Administrador, conecte um **plug HDMI Dummy** (ou adaptador USB-C → HDMI Dummy) no notebook. O Windows reconhece um segundo monitor físico nativo sem instalar nada.
- **Dica de Áudio:** selecione a saída de áudio do plug HDMI Dummy em `⚙ → Saída de áudio` no LumaDesk para ouvir o som apenas no tablet.

---

## Compilando a partir do Código-Fonte

### Windows Sender (.NET 8 / WPF)
```bash
dotnet test windows-sender/tests/LumaDesk.Tests.csproj -c Release
dotnet publish windows-sender/LumaDesk.csproj -c Release -r win-x64 --self-contained true -o publish/
```

### Android Receiver (Kotlin / Jetpack Compose)
```bash
./gradlew assembleDebug
```

---

## Arquitetura de Portas

| Porta | Protocolo | Função |
| --- | --- | --- |
| `47989` | TCP | Canal de mídia (`LumaFrame v1`: configuração, SPS/PPS/VPS, Keyframes IDR, fallback de vídeo e áudio PCM) |
| `47997` | UDP | Auto-descoberta LAN/USB-C |
| `47998` | UDP | Vídeo P-frames com correção de erros **XOR FEC** |
| `47999` | TCP | Controle bidirecional, sincronização de ajustes ao vivo, toque, caneta e teclado |

---

## Créditos, Referências e Licenças

O **LumaDesk** é licenciado sob a [**Licença MIT**](LICENSE).

Este projeto só atingiu este nível de estabilidade e baixa latência graças ao conhecimento aberto da comunidade e às excelentes bibliotecas open-source utilizadas. Confira os créditos completos e licenças em [**`THIRD_PARTY_NOTICES.md`**](THIRD_PARTY_NOTICES.md):

- **[Sunshine](https://github.com/LizardByte/Sunshine)** *(GPL-3.0)* — Referência arquitetural para captura DXGI Desktop Duplication orientada a eventos, pipeline GPU zero-copy NV12 com Media Foundation e padronização de portas.
- **[Moonlight Android](https://github.com/moonlight-stream/moonlight-android)** *(GPL-3.0)* — Referência arquitetural para seleção de decoders de baixa latência (`MediaCodec`/Codec2), frame pacing com `Choreographer` e vídeo UDP + FEC.
- **[spacedesk](https://www.spacedesk.net/)** — Referência de experiência de monitor estendido, fallback resiliente TCP e tolerância de reconexão em oscilações de rede.
- **[Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows)** *(MIT)* — Bindings .NET para Direct3D 11, DXGI e Media Foundation.
- **[NAudio](https://github.com/naudio/NAudio)** *(MIT)* — Captura de áudio Windows WASAPI Loopback.
- **[FFmpeg](https://ffmpeg.org/)** *(LGPL/GPL)* — Motor opcional de fallback para captura/codificação.
- **[Jetpack Compose / AndroidX](https://developer.android.com/jetpack/compose)** *(Apache-2.0)* e **[Kotlin Coroutines](https://github.com/JetBrains/kotlin)** *(Apache-2.0)* — Base do aplicativo Android.

---

## Contribuindo

Issues, sugestões e Pull Requests são muito bem-vindos! Se o LumaDesk ajudou você a transformar seu tablet em um 2º monitor sem precisar de permissão de administrador, considere deixar uma estrela no repositório.
