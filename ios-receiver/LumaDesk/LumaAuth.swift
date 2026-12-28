import Foundation
import CryptoKit
import Security

/// Criptografia de pareamento e autenticação mútua (Challenge-Response HMAC-SHA256).
/// Espelho exato de windows-sender/Security/LumaAuth.cs e Android LumaAuth.kt.
enum LumaAuth {
    static func generateRandomHex(byteCount: Int = 16) -> String {
        var bytes = [UInt8](repeating: 0, count: byteCount)
        _ = SecRandomCopyBytes(kSecRandomDefault, byteCount, &bytes)
        return bytes.map { String(format: "%02x", $0) }.joined()
    }

    static func generatePin6() -> String {
        var raw: UInt32 = 0
        _ = SecRandomCopyBytes(kSecRandomDefault, MemoryLayout<UInt32>.size, &raw)
        let num = Int(raw % 1_000_000)
        return String(format: "%06d", num)
    }

    static func derivePinKey(pin: String, tabletId: String, serverNonceHex: String) -> Data {
        let cleanPin = pin.filter { $0.isNumber }
        let input = "LUMADESK_PIN|\(cleanPin)|\(tabletId)|\(serverNonceHex)"
        let digest = SHA256.hash(data: Data(input.utf8))
        return Data(digest)
    }

    static func computePairProof(pinKey: Data, clientId: String, clientNonceHex: String) -> String {
        hmacHex(key: pinKey, message: "PAIR|\(clientId)|\(clientNonceHex)")
    }

    static func deriveSharedSecretHex(
        pinKey: Data,
        clientId: String,
        tabletId: String,
        serverNonceHex: String,
        clientNonceHex: String
    ) -> String {
        hmacHex(key: pinKey, message: "SECRET|\(clientId)|\(tabletId)|\(serverNonceHex)|\(clientNonceHex)")
    }

    static func computeAuthProof(
        sharedSecretHex: String,
        clientId: String,
        tabletId: String,
        serverNonceHex: String
    ) -> String {
        guard let key = hexToData(sharedSecretHex) else { return "" }
        return hmacHex(key: key, message: "AUTH|\(clientId)|\(tabletId)|\(serverNonceHex)")
    }

    static func fixedTimeEqualsHex(_ a: String?, _ b: String?) -> Bool {
        guard let a, let b, !a.isEmpty, !b.isEmpty else { return false }
        let ba = Array(a.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().utf8)
        let bb = Array(b.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().utf8)
        guard ba.count == bb.count else { return false }
        var diff: UInt8 = 0
        for i in 0..<ba.count {
            diff |= ba[i] ^ bb[i]
        }
        return diff == 0
    }

    static func sanitizeField(_ raw: String?, fallback: String = "iPad", maxLen: Int = 40) -> String {
        guard let raw else { return fallback }
        let cleaned = raw
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .filter { ch in
                ch != "\r" && ch != "\n" && ch != "|" && ch != "\t" && !ch.isNewline
            }
        let prefix = String(cleaned.prefix(maxLen))
        return prefix.isEmpty ? fallback : prefix
    }

    private static func hmacHex(key: Data, message: String) -> String {
        let symKey = SymmetricKey(data: key)
        let mac = HMAC<SHA256>.authenticationCode(for: Data(message.utf8), using: symKey)
        return mac.map { String(format: "%02x", $0) }.joined()
    }

    private static func hexToData(_ hex: String) -> Data? {
        let s = hex.trimmingCharacters(in: .whitespacesAndNewlines)
        guard s.count >= 2, s.count % 2 == 0 else { return nil }
        var out = Data(capacity: s.count / 2)
        var idx = s.startIndex
        while idx < s.endIndex {
            let next = s.index(idx, offsetBy: 2)
            guard let byte = UInt8(s[idx..<next], radix: 16) else { return nil }
            out.append(byte)
            idx = next
        }
        return out
    }
}
