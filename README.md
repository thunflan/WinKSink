# LumaDesk — Monitor Estendido Minimalista (100% Zero ADM no Windows)

Transforme seu tablet Android em um **2º monitor estendido** com cores reais, **toque nativo do Windows**, **caneta stylus (Windows Ink)**, **teclado físico ABNT2** e **áudio WASAPI** — sem privilégios de Administrador, sem instalar drivers e sem prompts de firewall no Windows.

---

## Principais Recursos

- **100% Zero ADM no Windows:** manifest `asInvoker` + `PerMonitorV2` (coordenadas físicas corretas mesmo com escala 125%/150%), apenas conexões de saída (sem abrir portas servidoras no PC).
- **Auto-descoberta sem digitar IP:** encontra automaticamente o tablet priorizando **Cabo USB-C (Ancoragem USB / RNDIS / NCM)** → **USB-C ADB** → **Wi-Fi Local**, com **auto-conexão** e **reconexão contínua**.
- **Estabilidade Blindada (`LumaFrame v1`):**
  - Framing binário de 16 bytes em TCP `:9000` separando `STREAM_CONFIG`, `VIDEO_CONFIG` (`SPS/PPS/VPS`), `VIDEO_FRAME` (Access Units completas), `AUDIO_PCM` e `HEARTBEAT`.
  - Leitura assíncrona contínua do `StandardError` do `ffmpeg.exe` (elimina congelamentos por pipe cheio no Windows).
  - Fallback automático de captura (`gfxcapture` → `ddagrab` DXGI → `gdigrab` GDI) e de encoder (`NVENC`/`QSV`/`AMF` → `libx264`/`libx265`).
  - **Foreground Service no Android:** mantém a sessão viva mesmo ao alternar rapidamente de aplicativo no tablet.
- **Vídeo H.264 & HEVC (H.265 opcional):** `MediaCodec` zero-copy com `KEY_LOW_LATENCY`, recovery automático via `IDR` e escolha entre **Manter Proporção Original** (letterbox sem distorcer) ou **Preencher Tela**.
- **Controles Nativos Zero ADM (`TCP :9001`):**
  - **Toque Multi-Touch (`PT_TOUCH`)** até 10 dedos + modo alternativo **Trackpad** (1 dedo cursor, 2 dedos scroll/clique direito).
  - **Caneta Stylus (`PT_PEN` / Windows Ink):** pressão real (`0–1024`), inclinação (`tilt`), hover, botão lateral, borracha e rejeição de palma.
  - **Teclado físico (capa teclado Lenovo / Bluetooth):** `ScanCode` + caracteres acentuados ABNT2 (`ç`, `ã`, `é`) via `KEYEVENTF_UNICODE` + barra opcional de atalhos rápidos (`Win`, `Alt+Tab`, `Esc`, `Ctrl+Z/C/V`).
- **Áudio WASAPI Loopback (Zero ADM, sem VB-CABLE):** toggle rápido no PC e no tablet (48 kHz estéreo via `AudioTrack`), com seletor de saída de áudio nos ajustes avançados.
- **Visual *Dark Obsidian* Minimalista:** card compacto WPF no Windows (minimiza discretamente para a **System Tray**) e tela 100% limpa no Android (a pílula some após 3s e o painel abre na alça discreta da borda direita, sem bloquear o `X` das janelas do Windows).

---

## Como Usar (Zero ADM)

### 1. Pelo Cabo USB-C (Recomendado — sem ADB)
1. Conecte o tablet ao notebook com o cabo **USB-C**.
2. No tablet, ative **Configurações → Rede → Ancoragem USB (USB Tethering)**.
3. Abra o **LumaDesk** no tablet e execute **`LumaDesk.exe`** no Windows — o tablet é detectado automaticamente com badge **`USB-C`**.

*(Se preferir **USB-C via ADB**, basta ativar a Depuração USB no tablet e ter `adb.exe` no PATH ou na mesma pasta: o LumaDesk configura `adb forward` automaticamente.)*

### 2. Dica para Criar o 2º Monitor em Notebook Corporativo (Sem ADM)
Como instalar drivers virtuais (`IddCx`) exige Administrador, use um **plug HDMI Dummy** (ou adaptador USB-C → HDMI Dummy). O Windows reconhece como monitor físico real sem nenhum driver e sem UAC.
- **Dica de Áudio:** selecione a saída de áudio do plug HDMI Dummy nos ajustes avançados do LumaDesk (`⚙ → Saída de áudio`) para transmitir o som somente no tablet e deixar o notebook mudo.

---

## Atalhos no Tablet
- **Alça lateral direita** (meio da tela) ou **`Ctrl + Alt + M`**: abre/fecha o painel rápido.
- **Botão Voltar**: alterna o painel rápido durante a projeção.

---

## Builds Automáticos (GitHub Actions)
- **Android APK:** [`.github/workflows/android-build.yml`](.github/workflows/android-build.yml) → artefato **`LumaDesk-debug-apk`**
- **Windows Portátil (`LumaDesk.exe` + `ffmpeg.exe`):** [`.github/workflows/windows-sender-build.yml`](.github/workflows/windows-sender-build.yml) → artefato **`LumaDesk-portable-win64`**
