# LumaDesk

[English](README.md) | **Português (BR)**

**Transforme seu tablet Android, iPhone ou iPad em um 2º monitor estendido de ultra-baixa latência para Windows, macOS ou Linux — 100% Zero-ADM.**

[![Windows Build](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/windows-sender-build.yml)
[![Linux & macOS Build](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/desktop-sender-build.yml)
[![Android Build](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/android-build.yml)
[![iOS & iPadOS Build](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml/badge.svg)](https://github.com/thunflan/lumadesk/actions/workflows/ios-build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-22D3EE.svg)](LICENSE)

---

## Idiomas Disponíveis no App

O LumaDesk detecta automaticamente o idioma do sistema (com inglês como padrão global) e permite alternar a qualquer momento entre:
**English** • **Português** • **Español** • **Français** • **Deutsch** • **中文** • **日本語**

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
- **Entrada Nativa Completa (`:47999`):** Multi-Touch, Trackpad, Caneta Stylus (Windows Ink / Apple Pencil com pressão e inclinação), teclado físico e abertura automática/manual do teclado virtual do Windows ao tocar.
- **Auto-Update Integrado:** verifica novas releases no GitHub e atualiza automaticamente no Windows (Zero-ADM), Linux, macOS e Android.
- **Multi-idioma:** interface em 7 idiomas principais + detecção automática do sistema.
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
3. Abra o **LumaDesk** no tablet e execute o **`LumaDesk.exe`** no PC.
4. O tablet aparecerá automaticamente com o selo **`USB-C`** — clique em **Conectar agora**.

*(Também funciona automaticamente na mesma rede **Wi-Fi** ou via **IP manual**.)*

### 3. Dica para 2º Monitor Real sem ADM (Notebooks Corporativos)
Como drivers de monitor virtual exigem Administrador, conecte um **plug HDMI Dummy** (ou adaptador USB-C → HDMI Dummy) no notebook. O Windows reconhece um segundo monitor físico nativo sem instalar nada.
- **Dica de Áudio:** selecione a saída de áudio do plug HDMI Dummy em `⚙ → Saída de áudio` no LumaDesk para ouvir o som apenas no tablet.

---

## Arquitetura de Portas

| Porta | Protocolo | Função |
| --- | --- | --- |
| `47989` | TCP | Canal de mídia (`LumaFrame v1`: autenticação, configuração, SPS/PPS/VPS, Keyframes IDR, fallback de vídeo e áudio PCM) |
| `47997` | UDP | Auto-descoberta bidirecional LAN/USB-C |
| `47998` | UDP | Vídeo P-frames com correção de erros **XOR FEC** |
| `47999` | TCP | Controle bidirecional, pareamento PIN HMAC-SHA256, ajustes ao vivo, toque, caneta e teclado |

---

## Créditos, Referências e Licenças

O **LumaDesk** é licenciado sob a [**Licença MIT**](LICENSE). Confira todos os créditos em [**`THIRD_PARTY_NOTICES.md`**](THIRD_PARTY_NOTICES.md).
