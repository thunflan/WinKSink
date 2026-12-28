import Foundation

/// Protocolo binário LumaFrame v1 (TCP :47989, Big-Endian, cabeçalho fixo de 16 bytes).
enum LumaFrameProtocol {
    static let magic: UInt16 = 0x4C4D
    static let headerSize = 16
    static let maxPayloadBytes = 8 * 1024 * 1024

    static let typeStreamConfig: UInt8 = 0x01
    static let typeVideoConfig: UInt8 = 0x02
    static let typeVideoFrame: UInt8 = 0x03
    static let typeAudioPcm: UInt8 = 0x04
    static let typeHeartbeat: UInt8 = 0x05
    static let typeAuth: UInt8 = 0x09

    static let flagKeyframe: UInt8 = 0x01
    static let flagHevc: UInt8 = 0x02

    static let defaultMediaPort: UInt16 = 47989
    static let defaultControlPort: UInt16 = 47999
    static let defaultDiscoveryPort: UInt16 = 47997

    static let discoverRequest = "LUMADESK_DISCOVER_V1"
    static let discoverResponsePrefix = "LUMADESK_HERE_V1"

    struct Header {
        let type: UInt8
        let flags: UInt8
        let length: Int
        let ptsUs: Int64

        var isKeyframe: Bool { (flags & LumaFrameProtocol.flagKeyframe) != 0 }
        var isHevc: Bool { (flags & LumaFrameProtocol.flagHevc) != 0 }
    }

    struct StreamConfig {
        let codec: String
        let width: Int
        let height: Int
        let fps: Int

        var isHevc: Bool { codec.lowercased() == "hevc" || codec.lowercased() == "h265" }

        static func parse(_ raw: String) -> StreamConfig? {
            let parts = raw.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "|")
            guard parts.count >= 4,
                  let w = Int(parts[1]), w > 0,
                  let h = Int(parts[2]), h > 0,
                  let fps = Int(parts[3]), fps > 0 else { return nil }
            return StreamConfig(codec: String(parts[0]).lowercased(), width: w, height: h, fps: fps)
        }
    }

    static func parseHeader(_ data: Data) -> Header? {
        guard data.count >= headerSize else { return nil }
        let m = (UInt16(data[data.startIndex]) << 8) | UInt16(data[data.startIndex + 1])
        guard m == magic else { return nil }
        let type = data[data.startIndex + 2]
        let flags = data[data.startIndex + 3]
        let len = (Int(data[data.startIndex + 4]) << 24)
            | (Int(data[data.startIndex + 5]) << 16)
            | (Int(data[data.startIndex + 6]) << 8)
            | Int(data[data.startIndex + 7])
        guard len >= 0, len <= maxPayloadBytes else { return nil }
        var pts: Int64 = 0
        for i in 0..<8 {
            pts = (pts << 8) | Int64(data[data.startIndex + 8 + i])
        }
        return Header(type: type, flags: flags, length: len, ptsUs: pts)
    }
}
