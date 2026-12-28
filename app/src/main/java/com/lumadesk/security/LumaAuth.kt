package com.lumadesk.security

import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * Criptografia de pareamento e autenticação mútua (Challenge-Response HMAC-SHA256).
 * Espelho exato de windows-sender/Security/LumaAuth.cs:
 * - O PIN de 6 dígitos nunca trafega em texto puro na rede.
 * - Após pareamento, ambos derivam localmente um segredo de 256 bits salvo para reconexão automática.
 */
object LumaAuth {
    private val rng = SecureRandom()

    fun generateRandomHex(byteCount: Int = 16): String {
        val bytes = ByteArray(byteCount)
        rng.nextBytes(bytes)
        return bytes.toHex()
    }

    fun generatePin6(): String {
        val value = rng.nextInt(1_000_000)
        return String.format(java.util.Locale.US, "%06d", value)
    }

    fun derivePinKey(pin: String, tabletId: String, serverNonceHex: String): ByteArray {
        val cleanPin = pin.filter { it.isDigit() }
        val input = "LUMADESK_PIN|$cleanPin|$tabletId|$serverNonceHex"
        return MessageDigest.getInstance("SHA-256").digest(input.toByteArray(Charsets.UTF_8))
    }

    fun computePairProof(pinKey: ByteArray, clientId: String, clientNonceHex: String): String {
        val msg = "PAIR|$clientId|$clientNonceHex"
        return hmacHex(pinKey, msg)
    }

    fun deriveSharedSecretHex(
        pinKey: ByteArray,
        clientId: String,
        tabletId: String,
        serverNonceHex: String,
        clientNonceHex: String
    ): String {
        val msg = "SECRET|$clientId|$tabletId|$serverNonceHex|$clientNonceHex"
        return hmacHex(pinKey, msg)
    }

    fun computeAuthProof(
        sharedSecretHex: String,
        clientId: String,
        tabletId: String,
        serverNonceHex: String
    ): String {
        val key = hexToBytes(sharedSecretHex) ?: return ""
        val msg = "AUTH|$clientId|$tabletId|$serverNonceHex"
        return hmacHex(key, msg)
    }

    fun fixedTimeEqualsHex(a: String?, b: String?): Boolean {
        if (a.isNullOrEmpty() || b.isNullOrEmpty()) return false
        val ba = a.trim().lowercase().toByteArray(Charsets.US_ASCII)
        val bb = b.trim().lowercase().toByteArray(Charsets.US_ASCII)
        return ba.size == bb.size && MessageDigest.isEqual(ba, bb)
    }

    fun sanitizeField(raw: String?, fallback: String = "Android", maxLen: Int = 40): String {
        if (raw.isNullOrBlank()) return fallback
        val cleaned = buildString {
            for (ch in raw.trim()) {
                if (ch == '\r' || ch == '\n' || ch == '|' || ch == '\t' || ch.isISOControl()) continue
                append(ch)
                if (length >= maxLen) break
            }
        }
        return cleaned.ifEmpty { fallback }
    }

    private fun hmacHex(key: ByteArray, message: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(key, "HmacSHA256"))
        return mac.doFinal(message.toByteArray(Charsets.UTF_8)).toHex()
    }

    private fun ByteArray.toHex(): String {
        val out = CharArray(size * 2)
        val hex = "0123456789abcdef"
        for (i in indices) {
            val v = this[i].toInt() and 0xFF
            out[i * 2] = hex[v ushr 4]
            out[i * 2 + 1] = hex[v and 0x0F]
        }
        return String(out)
    }

    private fun hexToBytes(hex: String): ByteArray? {
        val s = hex.trim()
        if (s.length % 2 != 0 || s.isEmpty()) return null
        return try {
            ByteArray(s.length / 2) { i ->
                s.substring(i * 2, i * 2 + 2).toInt(16).toByte()
            }
        } catch (_: Exception) {
            null
        }
    }
}
