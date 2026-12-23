# LumaDesk

**Transforme seu tablet Android em um 2º monitor estendido de ultra-baixa latência para Windows — 100% Zero-ADM.**

> *Turn your Android tablet into an ultra-low-latency extended second monitor for Windows — 100% Zero-Admin (no UAC, no drivers, no firewall prompts).*

[![Windows Build](https://github.com/thunflan/WinKSink/actions/workflows/windows-sender-build.yml/badge.svg)](https://github.com/thunflan/WinKSink/actions/workflows/windows-sender-build.yml)
[![Android Build](https://github.com/thunflan/WinKSink/actions/workflows/android-build.yml/badge.svg)](https://github.com/thunflan/WinKSink/actions/workflows/android-build.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-22D3EE.svg)](LICENSE)

---

## Por que o LumaDesk?

A maioria das soluções de 2º monitor exige privilégios de Administrador no Windows para instalar drivers virtuais (`IddCx`), serviços do sistema ou regras de firewall — o que impede o uso em notebooks corporativos.

O **LumaDesk** inverte a arquitetura: o **tablet Android atua como servidor** e o **Windows apenas inicia conexões de saída** (`asInvoker`), rodando como um executável portátil **100% Zero-ADM**, com captura e codificação nativa direto na GPU.

---

## Principais Recursos

- **100% Zero-ADM no Windows:** executável portátil `LumaDesk.exe` (`asInvoker` + `PerMonitorV2` DPI aware), sem instalador, sem driver e sem alerta de firewall.
- **Motor Nativo GPU Zero-Copy (`DXGI-HW`):**
  - Captura de tela orientada a eventos via **DXGI Desktop Duplication** (`IDXGIOutputDuplication`), composição nativa do cursor de hardware do Windows e conversão `BGRA → NV12` na GPU com **ring buffer de 3 texturas**.
  - Codificação por hardware via **Media Foundation** (`Intel Quick Sync`, `NVIDIA NVENC`, `AMD AMF`) em **HEVC (H.265)** ou **H.264**, com `MF_LOW_LATENCY`, suporte a **1080p@60 / 90 / 120 FPS** e fallback automático para **FFmpeg** se o encoder nativo falhar.
- **Decodificação Ultra-Rápida no Android:**
  - `MediaCodec` zero-copy com seleção priorizada de decoders de baixa latência (`c2.qti.*.low_latency`, etc.), `Surface.setFrameRate` e tela mantida sempre acesa enquanto conectado (`FLAG_KEEP_SCREEN_ON`).
- **Rede Resiliente (Padrão Sunshine `47989` / `47997–47999`):**
  - Auto-descoberta priorizando **Cabo USB-C (Ancoragem USB / RNDIS)** → **USB-C ADB** → **Wi-Fi Local**.
  - Transporte inteligente **Auto**: testa **UDP + XOR FEC (`:47998`)** em tempo real e mantém fallback transparente em **TCP (`:47989`)** a 60 FPS caso o roteador ou firewall corporativo bloqueie UDP.
- **Entrada Nativa Completa (`:47999`):**
  - **Multi-Touch (`PT_TOUCH`)** até 10 dedos + modo **Trackpad** (1 dedo cursor, 2 dedos scroll e clique direito).
  - **Caneta Stylus (`PT_PEN` / Windows Ink):** pressão real (`0–1024`), inclinação (`tilt`), hover, botão lateral, borracha e rejeição de palma.
  - **Teclado físico (ABNT2 / Bluetooth / capa teclado):** `ScanCode` + acentuação via `KEYEVENTF_UNICODE` + barra opcional de atalhos (`Win`, `Alt+Tab`, `Esc`, `Ctrl+Z/C/V`).
- **Áudio WASAPI Loopback (Zero-ADM):** streaming de áudio 48 kHz estéreo direto do Windows para o tablet, com seletor de dispositivo de saída e controle de volume/mute nos dois lados.
- **Visual *Dark Obsidian* Minimalista:** interface limpa e discreta no Windows (com minimização para a bandeja) e no Android (controles ocultos automaticamente durante o uso + painel lateral de diagnóstico em tempo real).

---

## Como Baixar e Usar

### 1. Download (Builds Automáticos)
Acesse a aba [**Actions**](https://github.com/thunflan/WinKSink/actions) deste repositório e baixe os artefatos mais recentes:
- **Windows:** `LumaDesk-portable-win64` (`LumaDesk.exe` portátil — não precisa instalar)
- **Android:** `LumaDesk-debug-apk` (`LumaDesk.apk`)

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
