# Avisos de Terceiros, Créditos e Referências / Third-Party Notices & Credits

O **LumaDesk** é uma implementação original de código aberto desenvolvida do zero com foco em operação **100% Zero-ADM no Windows** e ultra-baixa latência para tablets Android.

Este documento reconhece e credita todas as bibliotecas de terceiros integradas ao projeto e os projetos consolidados de referência cuja arquitetura e boas práticas inspiraram o design do LumaDesk.

---

## 1. Referências Arquiteturais e Inspirações Técnicas

Nenhum código-fonte proprietário ou copiado desses projetos foi incorporado; entretanto, conceitos arquiteturais amplamente estudados e documentados pela comunidade foram usados como referência:

### Sunshine (`LizardByte/Sunshine`)
- **Projeto:** <https://github.com/LizardByte/Sunshine>
- **Licença do projeto original:** GNU General Public License v3.0 (GPL-3.0)
- **O que inspirou no LumaDesk:**
  - Pipeline nativo de captura de tela via **DXGI Desktop Duplication** (`IDXGIOutputDuplication`) orientado a eventos de frame na GPU.
  - Estratégia de **ring buffer de texturas NV12 na GPU** (zero-copy) com `Media Foundation` em modo de baixa latência (`MF_LOW_LATENCY`) e precisão de timer (`timeBeginPeriod(1)`).
  - Faixa de portas de streaming inspirada no ecossistema Sunshine (`47989`, `47997`–`47999`).

### Moonlight Android (`moonlight-stream/moonlight-android`)
- **Projeto:** <https://github.com/moonlight-stream/moonlight-android>
- **Licença do projeto original:** GNU General Public License v3.0 (GPL-3.0)
- **O que inspirou no LumaDesk:**
  - Seleção priorizada de decoders de hardware de baixa latência no Android (`MediaCodec` / Codec2, incluindo chaves de baixa latência para SoCs Qualcomm Snapdragon, MediaTek e Exynos).
  - Sincronização de apresentação no `Surface` com `Surface.setFrameRate` e `Choreographer` pacing.
  - Conceitos de transporte de vídeo em **UDP com paridade XOR FEC** e recuperação rápida de keyframes IDR.

### spacedesk
- **Projeto:** <https://www.spacedesk.net/>
- **Tipo:** Software comercial/proprietário de display virtual
- **O que inspirou no LumaDesk:**
  - Experiência de uso de monitor estendido em tablets e notebooks.
  - Fallback resiliente para **TCP** quando o roteador/firewall bloqueia UDP, além da janela de tolerância (*Connection Loss Delay*) para reconexões transparentes em oscilações rápidas de Wi-Fi.

---

## 2. Bibliotecas e Dependências Utilizadas

### Windows Sender (`windows-sender/`)

| Biblioteca | Projeto / Origem | Licença | Uso no LumaDesk |
| --- | --- | --- | --- |
| **Vortice.Direct3D11 / Vortice.DXGI / Vortice.MediaFoundation** | [amerkoleci/Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) | MIT | Bindings .NET para Direct3D 11, DXGI Desktop Duplication, Video Processor (BGRA → NV12) e Media Foundation MFTs (Intel QSV, NVENC, AMF). |
| **NAudio** | [naudio/NAudio](https://github.com/naudio/NAudio) | MIT | Captura de áudio do sistema em tempo real via Windows WASAPI Loopback (48 kHz estéreo, Zero-ADM). |
| **FFmpeg** *(opcional / fallback)* | [ffmpeg.org](https://ffmpeg.org/) | LGPL v2.1+ / GPL v2+ | Motor de fallback opcional (`gfxcapture` / `ddagrab` / `gdigrab`) quando o encoder nativo DXGI/MFT não está disponível ou sofre watchdog. Distribuído separadamente no pacote portátil conforme a licença da build utilizada. |
| **.NET 8 Runtime & WPF** | [dotnet/runtime](https://github.com/dotnet/runtime) / [dotnet/wpf](https://github.com/dotnet/wpf) | MIT | Plataforma de execução self-contained e interface gráfica *Dark Obsidian* no Windows. |
| **xUnit** *(apenas testes)* | [xunit/xunit](https://github.com/xunit/xunit) | Apache-2.0 | Suíte de testes unitários do protocolo, FEC e parser de endpoints. |

### Android Receiver (`app/`)

| Biblioteca | Projeto / Origem | Licença | Uso no LumaDesk |
| --- | --- | --- | --- |
| **Jetpack Compose & Material 3** | [AndroidX / Google](https://developer.android.com/jetpack/compose) | Apache-2.0 | Interface declarativa *Dark Obsidian*, painel flutuante e barra de atalhos no tablet. |
| **AndroidX Core / Lifecycle / Activity** | [AndroidX / Google](https://developer.android.com/jetpack/androidx) | Apache-2.0 | Ciclo de vida da Activity, Foreground Service e compatibilidade Android. |
| **Kotlin & Kotlinx Coroutines** | [JetBrains/kotlin](https://github.com/JetBrains/kotlin) | Apache-2.0 | Linguagem base e concorrência estruturada para rede, áudio e decodificação. |

---

## 3. Aviso sobre FFmpeg

O LumaDesk Windows inclui no pacote portátil de CI (`LumaDesk-portable-win64`) um executável `ffmpeg.exe` apenas como motor de fallback externo (invocado via processo separado, sem linkagem estática). Os termos de licença e código-fonte do FFmpeg estão disponíveis em <https://ffmpeg.org/legal.html>.
