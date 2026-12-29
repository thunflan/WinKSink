import Foundation

/// Localização multi-idioma para iPhone e iPad (padrão global: English, + PT, ES, FR, DE, ZH, JA).
final class L10n: ObservableObject {
    static let shared = L10n()

    struct Option: Identifiable {
        var id: String { code }
        let code: String
        let shortLabel: String
    }

    static let options: [Option] = [
        Option(code: "auto", shortLabel: "AUTO"),
        Option(code: "en", shortLabel: "EN"),
        Option(code: "pt", shortLabel: "PT"),
        Option(code: "es", shortLabel: "ES"),
        Option(code: "fr", shortLabel: "FR"),
        Option(code: "de", shortLabel: "DE"),
        Option(code: "zh", shortLabel: "中文"),
        Option(code: "ja", shortLabel: "JA")
    ]

    @Published var selectedCode: String {
        didSet {
            UserDefaults.standard.set(selectedCode, forKey: "lumadesk_lang")
            resolved = Self.resolve(selectedCode)
        }
    }
    @Published private(set) var resolved: String = "en"

    private init() {
        let saved = UserDefaults.standard.string(forKey: "lumadesk_lang") ?? "auto"
        self.selectedCode = saved
        self.resolved = Self.resolve(saved)
    }

    func cycle() {
        let idx = Self.options.firstIndex(where: { $0.code == selectedCode }) ?? 0
        selectedCode = Self.options[(idx + 1) % Self.options.count].code
    }

    func t(_ key: String) -> String {
        Self.table[resolved]?[key] ?? Self.table["en"]?[key] ?? key
    }

    private static func resolve(_ code: String) -> String {
        let c: String
        if code == "auto" {
            c = String((Locale.preferredLanguages.first ?? "en").prefix(2)).lowercased()
        } else {
            c = code.lowercased()
        }
        return table[c] != nil ? c : "en"
    }

    private static let table: [String: [String: String]] = [
        "en": [
            "ready": "Ready", "paused": "Paused", "waiting_pc": "Waiting for LumaDesk on PC",
            "receiver_paused": "Receiver paused", "pin_header": "PAIRING PIN (1ST CONNECTION)",
            "new_pin": "New PIN", "forget": "Forget", "pcs_on_net": "COMPUTERS ON NETWORK",
            "paired": "Paired", "new_dev": "New", "connect": "Connect", "connecting": "Connecting...",
            "device_addr": "THIS DEVICE ADDRESS", "connect_wifi": "Connect to local Wi-Fi",
            "pause_btn": "Pause receiver", "start_btn": "Start receiver",
            "update_avail": "New version available", "download": "Download",
            "fill": "Fill screen", "fit": "Original aspect", "pc_kb": "PC On-Screen Keyboard",
            "disconnect": "Disconnect"
        ],
        "pt": [
            "ready": "Pronto", "paused": "Pausado", "waiting_pc": "Aguardando LumaDesk no PC",
            "receiver_paused": "Receptor pausado", "pin_header": "PIN DE PAREAMENTO (1ª CONEXÃO)",
            "new_pin": "Novo PIN", "forget": "Esquecer", "pcs_on_net": "COMPUTADORES NA REDE",
            "paired": "Pareado", "new_dev": "Novo", "connect": "Conectar", "connecting": "Conectando...",
            "device_addr": "ENDEREÇO DESTE DISPOSITIVO", "connect_wifi": "Conecte-se ao Wi-Fi local",
            "pause_btn": "Pausar receptor", "start_btn": "Ativar receptor",
            "update_avail": "Nova versão disponível", "download": "Baixar",
            "fill": "Preencher tela", "fit": "Proporção original", "pc_kb": "Teclado virtual do PC",
            "disconnect": "Desconectar"
        ],
        "es": [
            "ready": "Listo", "paused": "Pausado", "waiting_pc": "Esperando LumaDesk en PC",
            "receiver_paused": "Receptor en pausa", "pin_header": "PIN DE EMPAREJAMIENTO",
            "new_pin": "Nuevo PIN", "forget": "Olvidar", "pcs_on_net": "EQUIPOS EN LA RED",
            "paired": "Emparejado", "new_dev": "Nuevo", "connect": "Conectar", "connecting": "Conectando...",
            "device_addr": "DIRECCIÓN DE ESTE DISPOSITIVO", "connect_wifi": "Conéctate al Wi-Fi local",
            "pause_btn": "Pausar receptor", "start_btn": "Activar receptor",
            "update_avail": "Nueva versión disponible", "download": "Descargar",
            "fill": "Llenar pantalla", "fit": "Proporción original", "pc_kb": "Teclado en pantalla PC",
            "disconnect": "Desconectar"
        ],
        "fr": [
            "ready": "Prêt", "paused": "En pause", "waiting_pc": "En attente de LumaDesk sur PC",
            "receiver_paused": "Récepteur en pause", "pin_header": "CODE PIN (1RE CONNEXION)",
            "new_pin": "Nouveau PIN", "forget": "Oublier", "pcs_on_net": "ORDINATEURS SUR LE RÉSEAU",
            "paired": "Appairé", "new_dev": "Nouveau", "connect": "Connecter", "connecting": "Connexion...",
            "device_addr": "ADRESSE DE CET APPAREIL", "connect_wifi": "Connectez-vous au Wi-Fi",
            "pause_btn": "Mettre en pause", "start_btn": "Activer",
            "update_avail": "Nouvelle version disponible", "download": "Télécharger",
            "fill": "Remplir l'écran", "fit": "Format d'origine", "pc_kb": "Clavier virtuel PC",
            "disconnect": "Déconnecter"
        ],
        "de": [
            "ready": "Bereit", "paused": "Pausiert", "waiting_pc": "Warte auf LumaDesk am PC",
            "receiver_paused": "Empfänger pausiert", "pin_header": "KOPPLUNGS-PIN",
            "new_pin": "Neue PIN", "forget": "Löschen", "pcs_on_net": "COMPUTER IM NETZWERK",
            "paired": "Gekoppelt", "new_dev": "Neu", "connect": "Verbinden", "connecting": "Verbinde...",
            "device_addr": "GERÄTEADRESSE", "connect_wifi": "Mit WLAN verbinden",
            "pause_btn": "Pausieren", "start_btn": "Starten",
            "update_avail": "Neue Version verfügbar", "download": "Laden",
            "fill": "Vollbild", "fit": "Originalformat", "pc_kb": "PC-Bildschirmtastatur",
            "disconnect": "Trennen"
        ],
        "zh": [
            "ready": "就绪", "paused": "已暂停", "waiting_pc": "等待电脑端 LumaDesk 连接",
            "receiver_paused": "接收端已暂停", "pin_header": "配对 PIN 码（首次连接）",
            "new_pin": "刷新 PIN", "forget": "清除配对", "pcs_on_net": "局域网中的电脑",
            "paired": "已配对", "new_dev": "新设备", "connect": "连接", "connecting": "连接中...",
            "device_addr": "本机地址", "connect_wifi": "请连接局域网 Wi-Fi",
            "pause_btn": "暂停接收", "start_btn": "启动接收",
            "update_avail": "发现新版本", "download": "下载",
            "fill": "铺满屏幕", "fit": "原始比例", "pc_kb": "电脑屏幕键盘",
            "disconnect": "断开连接"
        ],
        "ja": [
            "ready": "待機中", "paused": "一時停止", "waiting_pc": "PCのLumaDeskを待機中",
            "receiver_paused": "レシーバー停止中", "pin_header": "ペアリングPIN（初回のみ）",
            "new_pin": "PIN更新", "forget": "解除", "pcs_on_net": "ネットワーク上のPC",
            "paired": "ペア済", "new_dev": "新規", "connect": "接続", "connecting": "接続中...",
            "device_addr": "このデバイスのアドレス", "connect_wifi": "ローカルWi-Fiに接続",
            "pause_btn": "一時停止", "start_btn": "開始",
            "update_avail": "新しいバージョン", "download": "ダウンロード",
            "fill": "画面に合わせる", "fit": "元の比率", "pc_kb": "PCスクリーンキーボード",
            "disconnect": "切断"
        ]
    ]
}
