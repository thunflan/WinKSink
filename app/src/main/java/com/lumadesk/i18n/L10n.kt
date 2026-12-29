package com.lumadesk.i18n

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.Locale

data class LangOption(val code: String, val label: String, val shortLabel: String)

/**
 * Localização reativa multi-idioma para o app Android (Jetpack Compose).
 * Padrão global: Inglês (en), com detecção automática do sistema e 7 idiomas principais.
 */
object L10n {
    private const val PREF_KEY = "app_language"

    val options = listOf(
        LangOption("auto", "Auto", "AUTO"),
        LangOption("en", "English", "EN"),
        LangOption("pt", "Português", "PT"),
        LangOption("es", "Español", "ES"),
        LangOption("fr", "Français", "FR"),
        LangOption("de", "Deutsch", "DE"),
        LangOption("zh", "中文", "中文"),
        LangOption("ja", "日本語", "JA")
    )

    private val _selectedCode = MutableStateFlow("auto")
    val selectedCode: StateFlow<String> = _selectedCode.asStateFlow()

    private val _resolvedLang = MutableStateFlow("en")
    val resolvedLang: StateFlow<String> = _resolvedLang.asStateFlow()

    fun init(context: Context) {
        val prefs = context.applicationContext.getSharedPreferences("lumadesk_prefs", Context.MODE_PRIVATE)
        val saved = prefs.getString(PREF_KEY, "auto") ?: "auto"
        apply(saved)
    }

    fun setLanguage(context: Context, code: String) {
        context.applicationContext.getSharedPreferences("lumadesk_prefs", Context.MODE_PRIVATE)
            .edit().putString(PREF_KEY, code).apply()
        apply(code)
    }

    fun cycleLanguage(context: Context) {
        val idx = options.indexOfFirst { it.code == _selectedCode.value }.coerceAtLeast(0)
        val next = options[(idx + 1) % options.size]
        setLanguage(context, next.code)
    }

    private fun apply(code: String) {
        _selectedCode.value = code
        val effective = if (code == "auto") {
            Locale.getDefault().language.lowercase()
        } else {
            code.lowercase()
        }
        _resolvedLang.value = if (table.containsKey(effective)) effective else "en"
    }

    fun t(key: String, lang: String = _resolvedLang.value): String =
        table[lang]?.get(key) ?: table["en"]?.get(key) ?: key

    private val table: Map<String, Map<String, String>> = mapOf(
        "en" to mapOf(
            "ready" to "Ready",
            "paused" to "Paused",
            "waiting_pc" to "Waiting for LumaDesk on PC",
            "receiver_paused" to "Receiver paused",
            "usb_priority" to "USB-C cable detected • automatic priority",
            "auto_disc_sub" to "Auto-discovery via USB-C or Wi-Fi • PIN protected",
            "pin_header" to "PAIRING PIN (1ST CONNECTION)",
            "new_pin" to "New PIN",
            "forget" to "Forget",
            "pcs_on_net" to "COMPUTERS ON NETWORK",
            "paired" to "Paired",
            "new_dev" to "New",
            "connect" to "Connect",
            "connecting" to "Connecting...",
            "no_network" to "No active network detected",
            "start_receiver" to "Start receiver",
            "pause" to "Pause",
            "diag" to "Diagnostics",
            "hide_log" to "Hide log",
            "copy_log" to "Copy log",
            "update_avail" to "New version available",
            "update_btn" to "Update",
            "downloading" to "Downloading",
            "disconnect" to "Pause / Disconnect",
            "auto_kb_on" to "Auto KB",
            "auto_kb_off" to "Auto KB OFF",
            "win_kb" to "PC Keyboard",
            "shortcuts" to "Shortcuts",
            "audio_on" to "Audio ON",
            "audio_off" to "Audio OFF",
            "fill" to "Fill",
            "fit" to "Fit"
        ),
        "pt" to mapOf(
            "ready" to "Pronto",
            "paused" to "Pausado",
            "waiting_pc" to "Aguardando LumaDesk no PC",
            "receiver_paused" to "Receptor pausado",
            "usb_priority" to "Cabo USB-C detectado • prioridade automática",
            "auto_disc_sub" to "Descoberta automática via USB-C ou Wi-Fi • Protegido por PIN",
            "pin_header" to "PIN DE PAREAMENTO (1ª CONEXÃO)",
            "new_pin" to "Novo PIN",
            "forget" to "Esquecer",
            "pcs_on_net" to "COMPUTADORES NA REDE",
            "paired" to "Pareado",
            "new_dev" to "Novo",
            "connect" to "Conectar",
            "connecting" to "Conectando...",
            "no_network" to "Nenhuma rede ativa detectada",
            "start_receiver" to "Ativar receptor",
            "pause" to "Pausar",
            "diag" to "Diagnóstico",
            "hide_log" to "Ocultar log",
            "copy_log" to "Copiar log",
            "update_avail" to "Nova versão disponível",
            "update_btn" to "Atualizar",
            "downloading" to "Baixando",
            "disconnect" to "Pausar / Desconectar",
            "auto_kb_on" to "Teclado Auto",
            "auto_kb_off" to "Teclado OFF",
            "win_kb" to "Teclado Win",
            "shortcuts" to "Atalhos",
            "audio_on" to "Áudio ON",
            "audio_off" to "Áudio OFF",
            "fill" to "Preencher",
            "fit" to "Original"
        ),
        "es" to mapOf(
            "ready" to "Listo",
            "paused" to "Pausado",
            "waiting_pc" to "Esperando LumaDesk en PC",
            "receiver_paused" to "Receptor en pausa",
            "usb_priority" to "Cable USB-C detectado • prioridad automática",
            "auto_disc_sub" to "Detección automática por USB-C o Wi-Fi • Protegido por PIN",
            "pin_header" to "PIN DE EMPAREJAMIENTO (1ª CONEXIÓN)",
            "new_pin" to "Nuevo PIN",
            "forget" to "Olvidar",
            "pcs_on_net" to "EQUIPOS EN LA RED",
            "paired" to "Emparejado",
            "new_dev" to "Nuevo",
            "connect" to "Conectar",
            "connecting" to "Conectando...",
            "no_network" to "Sin red activa",
            "start_receiver" to "Activar receptor",
            "pause" to "Pausar",
            "diag" to "Diagnóstico",
            "hide_log" to "Ocultar log",
            "copy_log" to "Copiar log",
            "update_avail" to "Nueva versión disponible",
            "update_btn" to "Actualizar",
            "downloading" to "Descargando",
            "disconnect" to "Pausar / Desconectar",
            "auto_kb_on" to "Teclado Auto",
            "auto_kb_off" to "Teclado OFF",
            "win_kb" to "Teclado PC",
            "shortcuts" to "Atajos",
            "audio_on" to "Audio ON",
            "audio_off" to "Audio OFF",
            "fill" to "Llenar",
            "fit" to "Original"
        ),
        "fr" to mapOf(
            "ready" to "Prêt",
            "paused" to "En pause",
            "waiting_pc" to "En attente de LumaDesk sur PC",
            "receiver_paused" to "Récepteur en pause",
            "usb_priority" to "Câble USB-C détecté • priorité auto",
            "auto_disc_sub" to "Découverte auto USB-C ou Wi-Fi • Protégé par PIN",
            "pin_header" to "CODE PIN (1RE CONNEXION)",
            "new_pin" to "Nouveau PIN",
            "forget" to "Oublier",
            "pcs_on_net" to "ORDINATEURS SUR LE RÉSEAU",
            "paired" to "Appairé",
            "new_dev" to "Nouveau",
            "connect" to "Connecter",
            "connecting" to "Connexion...",
            "no_network" to "Aucun réseau actif",
            "start_receiver" to "Activer",
            "pause" to "Pause",
            "diag" to "Diagnostic",
            "hide_log" to "Masquer",
            "copy_log" to "Copier",
            "update_avail" to "Nouvelle version disponible",
            "update_btn" to "Mettre à jour",
            "downloading" to "Téléch.",
            "disconnect" to "Déconnecter",
            "auto_kb_on" to "Clavier Auto",
            "auto_kb_off" to "Clavier OFF",
            "win_kb" to "Clavier PC",
            "shortcuts" to "Raccourcis",
            "audio_on" to "Audio ON",
            "audio_off" to "Audio OFF",
            "fill" to "Remplir",
            "fit" to "Ajuster"
        ),
        "de" to mapOf(
            "ready" to "Bereit",
            "paused" to "Pausiert",
            "waiting_pc" to "Warte auf LumaDesk am PC",
            "receiver_paused" to "Empfänger pausiert",
            "usb_priority" to "USB-C erkannt • automatische Priorität",
            "auto_disc_sub" to "Auto-Erkennung über USB-C/WLAN • PIN-geschützt",
            "pin_header" to "KOPPLUNGS-PIN (1. VERBINDUNG)",
            "new_pin" to "Neue PIN",
            "forget" to "Löschen",
            "pcs_on_net" to "COMPUTER IM NETZWERK",
            "paired" to "Gekoppelt",
            "new_dev" to "Neu",
            "connect" to "Verbinden",
            "connecting" to "Verbinde...",
            "no_network" to "Kein aktives Netzwerk",
            "start_receiver" to "Starten",
            "pause" to "Pause",
            "diag" to "Diagnose",
            "hide_log" to "Ausblenden",
            "copy_log" to "Kopieren",
            "update_avail" to "Neue Version verfügbar",
            "update_btn" to "Aktualisieren",
            "downloading" to "Lade",
            "disconnect" to "Trennen",
            "auto_kb_on" to "Auto-Tast.",
            "auto_kb_off" to "Tast. AUS",
            "win_kb" to "PC-Tastatur",
            "shortcuts" to "Shortcuts",
            "audio_on" to "Audio EIN",
            "audio_off" to "Audio AUS",
            "fill" to "Füllen",
            "fit" to "Original"
        ),
        "zh" to mapOf(
            "ready" to "就绪",
            "paused" to "已暂停",
            "waiting_pc" to "等待电脑端 LumaDesk 连接",
            "receiver_paused" to "接收端已暂停",
            "usb_priority" to "已检测到 USB-C 线缆 • 自动优先",
            "auto_disc_sub" to "支持 USB-C / Wi-Fi 自动发现 • PIN 码保护",
            "pin_header" to "配对 PIN 码（首次连接）",
            "new_pin" to "刷新 PIN",
            "forget" to "清除配对",
            "pcs_on_net" to "局域网中的电脑",
            "paired" to "已配对",
            "new_dev" to "新设备",
            "connect" to "连接",
            "connecting" to "连接中...",
            "no_network" to "未检测到可用网络",
            "start_receiver" to "启动接收",
            "pause" to "暂停",
            "diag" to "诊断日志",
            "hide_log" to "隐藏日志",
            "copy_log" to "复制日志",
            "update_avail" to "发现新版本",
            "update_btn" to "更新",
            "downloading" to "下载中",
            "disconnect" to "断开连接",
            "auto_kb_on" to "自动键盘",
            "auto_kb_off" to "自动键盘关",
            "win_kb" to "电脑键盘",
            "shortcuts" to "快捷键",
            "audio_on" to "音频开",
            "audio_off" to "音频关",
            "fill" to "铺满",
            "fit" to "原比例"
        ),
        "ja" to mapOf(
            "ready" to "待機中",
            "paused" to "一時停止",
            "waiting_pc" to "PCのLumaDeskを待機中",
            "receiver_paused" to "レシーバー停止中",
            "usb_priority" to "USB-C検出 • 自動優先",
            "auto_disc_sub" to "USB-C / Wi-Fi自動検出 • PIN保護",
            "pin_header" to "ペアリングPIN（初回のみ）",
            "new_pin" to "PIN更新",
            "forget" to "解除",
            "pcs_on_net" to "ネットワーク上のPC",
            "paired" to "ペア済",
            "new_dev" to "新規",
            "connect" to "接続",
            "connecting" to "接続中...",
            "no_network" to "ネットワーク未検出",
            "start_receiver" to "開始",
            "pause" to "一時停止",
            "diag" to "診断",
            "hide_log" to "隠す",
            "copy_log" to "コピー",
            "update_avail" to "新しいバージョン",
            "update_btn" to "更新",
            "downloading" to "取得中",
            "disconnect" to "切断",
            "auto_kb_on" to "自動KB",
            "auto_kb_off" to "自動KB OFF",
            "win_kb" to "PCキーボード",
            "shortcuts" to "ショートカット",
            "audio_on" to "音声ON",
            "audio_off" to "音声OFF",
            "fill" to "全画面",
            "fit" to "原寸比"
        )
    )
}
