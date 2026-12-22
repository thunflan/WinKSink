# Win+K Sink — Monitor Estendido Colorido (Zero ADM no Windows)

Solução de **ultra-baixa latência** para usar o **Lenovo Idea Tab Pro Gen 2 (`TB390FU`)** como **2º monitor estendido em cores reais**, **sem privilégios de Administrador no Windows** e **sem alterar o driver do spacedesk**.

## Como Funciona

1. O driver já instalado do **spacedesk** mantém o **2º monitor virtual** ativo no Windows (em cores reais na GPU).
2. O **`WinKSinkSender.exe`** (portátil, **zero ADM**, sem instalação) captura esse 2º monitor em cores reais (`gdigrab` + coordenadas exatas do display virtual), codifica em **H.264 ultra-baixa latência** (auto-detecta `NVENC` → `QSV` → `AMF` → `libx264 ultrafast zerolatency`) e envia por **TCP `:9000` (`TCP_NODELAY`)**.
3. O **app Android (`WinKSink`)** recebe o stream H.264 Annex-B e entrega direto ao **`MediaCodec` (`SurfaceView` zero-copy, `KEY_LOW_LATENCY = 1`)**.

## Uso Diário (3 passos)

1. Abra o app **Win+K Sink** no tablet — ele já inicia ouvindo e exibe seu **`IP:9000`** na tela.
2. Conecte o **spacedesk** (pode minimizar/esconder a janela preto e branco) só para manter o 2º monitor virtual ativo no Windows.
3. Abra **`WinKSinkSender.exe`** no Windows:
   - Ele **já seleciona automaticamente o Monitor secundário (spacedesk)**.
   - Digite o **IP do tablet** e clique em **Iniciar transmissão**.

> **Dica de latência mínima via cabo USB-C:**
> No terminal do Windows, rode `adb reverse tcp:9000 tcp:9000` e coloque o IP **`127.0.0.1`** no `WinKSinkSender.exe`.

## Builds Automáticos (GitHub Actions)

- **Android APK:** [`.github/workflows/android-build.yml`](.github/workflows/android-build.yml) → artefato **`WinKSink-debug-apk`**
- **Windows Portátil (`.exe` + `ffmpeg.exe`):** [`.github/workflows/windows-sender-build.yml`](.github/workflows/windows-sender-build.yml) → artefato **`WinKSinkSender-portable-win64`**
