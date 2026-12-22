# Win+K Sink — Monitor Estendido Colorido (Zero ADM no Windows)

Solução de **ultra-baixa latência** para usar o **Lenovo Idea Tab Pro Gen 2 (`TB390FU`)** como **2º monitor estendido em cores reais**, com **mouse, toque, scroll e teclado (capa teclado Lenovo / Bluetooth)** — **sem privilégios de Administrador no Windows**.

## Recursos Principais

- **Vídeo H.264 Ultra-Baixa Latência (`TCP :9000`):** `MediaCodec` (`SurfaceView` zero-copy, `KEY_LOW_LATENCY = 1`, `KEY_MAX_B_FRAMES = 0`, renderização *skip-to-latest*).
- **Controles Nativos (`TCP :9001`, sem ADM):** toque na tela, mouse/touchpad da **capa teclado Lenovo** ou Bluetooth (hover, clique esquerdo/direito/meio, scroll) e **teclado físico** via `SendInput` (`user32.dll`).
- **Controle de Qualidade ao vivo (estilo spacedesk):** no HUD retrátil do tablet (canto superior direito `⚙`) ou no Windows Sender:
  - **Qualidade:** `Baixa` (6M / 75%), `Média` (10M / 85%), `Alta` (14M / 100%), `Ultra` (20M / 100%).
  - **FPS:** `30`, `60`, `90`, `120`.
  - **Latência:** **`Zero (Sem buffer / Direto)`** (`32 KB`, `gop=15`, `dequeueInputBuffer(0)`), `Equilibrado` (`64 KB`) ou `Estável` (`192 KB`).

## Conexão via Cabo USB-C (Sem precisar de `adb`!)

1. Conecte o tablet ao notebook com o cabo **USB-C**.
2. No tablet, abra **Configurações → Rede → Ancoragem USB (USB Tethering)** e ative.
3. Abra o app **Win+K Sink** no tablet e use o **novo IP** exibido na tela no `WinKSinkSender.exe`.
   *(Se preferir `adb reverse`, o botão verde `USB-C` no app Windows tenta configurar automaticamente as portas `9000` e `9001`.)*

## Builds Automáticos (GitHub Actions)

- **Android APK:** [`.github/workflows/android-build.yml`](.github/workflows/android-build.yml) → artefato **`WinKSink-debug-apk`**
- **Windows Portátil (`.exe` + `ffmpeg.exe`):** [`.github/workflows/windows-sender-build.yml`](.github/workflows/windows-sender-build.yml) → artefato **`WinKSinkSender-portable-win64`**
