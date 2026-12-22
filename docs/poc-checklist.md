# Checklist de Validação — Fase 0 (PoC na ROM Lenovo TB390FU)

Objetivo: confirmar que o `Lenovo Idea Tab Pro Gen 2` (Android 17, API 37, `SM8735P`) consegue anunciar o Information Element (IE) de **Wi-Fi Display Sink (`PRIMARY_SINK`)** e aparecer no **`Win+K`** do Windows usando **Shizuku / ADB (sem root)**.

## 1. Preparar Shizuku
1. Instale o app **Shizuku** no tablet.
2. Inicie o serviço via **Depuração sem fio** (ou `adb shell sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh`).
3. No ambiente de terminal do Antigravity, se quiser usar `rish` para diagnósticos elevados, configure `rish_shizuku.dex` no runtime (ou rode os comandos abaixo via `adb shell`).

## 2. Inspecionar Estado Atual do Wi-Fi Direct / WFD
Execute via `adb shell` (ou `rish -c`):

```bash
dumpsys wifip2p
dumpsys display | grep -iE "wfd|miracast|wifi display"
service list | grep -iE "wifi|p2p|display"
```

## 3. Validar Permissão de `setWfdInfo`
No app (via `WfdShizukuService`), ao tocar em **"Ativar receptor Win+K"**, verifique no Logcat:

```bash
adb logcat -s WfdShizukuService P2pSessionManager RtspWfdServer LowLatencyVideoDecoder
```

Critérios de sucesso da Fase 0:
- [ ] `Shizuku` concede permissão ao app (`uid=2000`).
- [ ] `setWfdInfo` (ou chamada equivalente em `IWifiP2pManager`) retorna **sem `SecurityException`**.
- [ ] `dumpsys wifip2p` exibe `wfdEnabled: true` e `deviceType: 1` (`PRIMARY_SINK`) ou equivalente.
- [ ] O tablet aparece na janela **`Win+K`** do Windows.
- [ ] Ao clicar para conectar no Windows, o `RtspWfdServer` recebe a conexão TCP na porta `:7236` (`M1` OPTIONS).
