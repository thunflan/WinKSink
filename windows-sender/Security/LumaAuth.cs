using System.Security.Cryptography;
using System.Text;

namespace LumaDesk.Security;

/// <summary>
/// Criptografia de pareamento e autenticação mútua (Challenge-Response HMAC-SHA256):
/// - O PIN de 6 dígitos NUNCA trafega em texto puro na rede.
/// - Na 1ª conexão, ambos derivam pinKey = SHA256(pin, tabletId, serverNonce) e validam
///   HMAC-SHA256; se válido, derivam localmente um segredo permanente de 256 bits (sharedSecret)
///   que fica salvo para autenticar automaticamente nas próximas conexões sem pedir PIN.
/// </summary>
public static class LumaAuth
{
    public static string GenerateRandomHex(int byteCount = 16)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static byte[] DerivePinKey(string pin, string tabletId, string serverNonceHex)
    {
        var cleanPin = new string((pin ?? "").Where(char.IsDigit).ToArray());
        var input = $"LUMADESK_PIN|{cleanPin}|{tabletId}|{serverNonceHex}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(input));
    }

    public static string ComputePairProof(byte[] pinKey, string clientId, string clientNonceHex)
    {
        var msg = $"PAIR|{clientId}|{clientNonceHex}";
        return HmacHex(pinKey, msg);
    }

    public static string DeriveSharedSecretHex(
        byte[] pinKey,
        string clientId,
        string tabletId,
        string serverNonceHex,
        string clientNonceHex)
    {
        var msg = $"SECRET|{clientId}|{tabletId}|{serverNonceHex}|{clientNonceHex}";
        return HmacHex(pinKey, msg);
    }

    public static string ComputeAuthProof(
        string sharedSecretHex,
        string clientId,
        string tabletId,
        string serverNonceHex)
    {
        var key = Convert.FromHexString(sharedSecretHex);
        var msg = $"AUTH|{clientId}|{tabletId}|{serverNonceHex}";
        return HmacHex(key, msg);
    }

    public static bool FixedTimeEqualsHex(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.ASCII.GetBytes(a.Trim().ToLowerInvariant());
        var bb = Encoding.ASCII.GetBytes(b.Trim().ToLowerInvariant());
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static string SanitizeField(string? raw, int maxLen = 40)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "PC";
        var sb = new StringBuilder(Math.Min(raw.Length, maxLen));
        foreach (var ch in raw.Trim())
        {
            if (ch is '\r' or '\n' or '|' or '\t') continue;
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= maxLen) break;
        }
        return sb.Length > 0 ? sb.ToString() : "PC";
    }

    private static string HmacHex(byte[] key, string message)
    {
        using var hmac = new HMACSHA256(key);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
