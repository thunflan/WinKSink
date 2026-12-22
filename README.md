# Win+K Sink — Lenovo Idea Tab Pro Gen 2

Receptor nativo **Miracast / Wi-Fi Display (Win+K)** para Android, focado em **ultra-baixa latência**, **Shizuku/ADB (sem root)** e interface simples de 1 toque.

## Diagnóstico Inicial (Fase 0 — Coletado no Tablet)

| Propriedade | Valor |
| :--- | :--- |
| Fabricante / Modelo | `LENOVO` / `TB390FU` |
| Android / SDK | `17` (API `37`) |
| SoC / Plataforma | `SM8735P` (`sun`) |
| `init.svc.wfdhdcphalservice` | `running` |
| `init.svc.wfdvndservice` | `running` |
| `persist.debug.wfd.enable` | `1` |
| `persist.sys.wfd.virtual` | `0` |

> **Observação:** Os serviços nativos de WFD da Qualcomm já estão em execução no sistema. O próximo passo da **Fase 0** é validar via **Shizuku / ADB** se `WifiP2pManager.setWfdInfo()` permite anunciar o tablet como `PRIMARY_SINK` na lista do `Win+K`. Veja [`docs/poc-checklist.md`](docs/poc-checklist.md).

## Estrutura do Projeto

- `app/src/main/java/com/wink/sink/ui/` — Interface Jetpack Compose (`HomeScreen`, `MirrorScreen` em paisagem imersiva com HUD flutuante discreto).
- `app/src/main/java/com/wink/sink/shizuku/` — Integração Shizuku (`WfdShizukuService`, `P2pSessionManager`) para configurar `WifiP2pWfdInfo` como `PRIMARY_SINK`.
- `app/src/main/java/com/wink/sink/rtsp/` — Servidor RTSP/WFD na porta `:7236` (`M1`–`M7`, keepalive `M16`, `wfd_idr_request`).
- `app/src/main/java/com/wink/sink/media/` — Pipeline de baixa latência sem ExoPlayer (`UdpTsReceiver` → `MpegTsDemuxer` → `LowLatencyVideoDecoder` em `SurfaceView` + `OptionalAudioPlayer` desligado por padrão).
- `app/src/main/java/com/wink/sink/stats/` — Métricas em tempo real (FPS, bitrate, perdas RTP, latência de decode).
- `docs/poc-checklist.md` — Checklist de validação da Fase 0 no `TB390FU`.

## Como Compilar

### Opção 1 — GitHub Actions (Recomendado, sem precisar de Android Studio)
O projeto já inclui [`.github/workflows/android-build.yml`](.github/workflows/android-build.yml) (mesma configuração do projeto `teste`: JDK 17 + Gradle `8.10.2`).
1. Crie um repositório no GitHub (ex.: `WinKSink`) e faça `git push` para `main`.
2. Na aba **Actions** do GitHub, o workflow **Build Win+K Sink Android APK** compila automaticamente e disponibiliza o artefato **`WinKSink-debug-apk`**.

### Opção 2 — Android Studio (Local)
1. Abra esta pasta no **Android Studio** (JDK 17+).
2. Sincronize o Gradle e compile para o tablet `TB390FU`.

### Execução no Tablet
1. Instale e inicie o **Shizuku** no tablet antes de tocar em **"Ativar receptor Win+K"**.
2. No Windows, pressione **`Win + K`** e selecione **`Lenovo Tab Pro Display`**.
