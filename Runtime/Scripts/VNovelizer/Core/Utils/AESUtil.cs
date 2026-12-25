using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>VNS2 使用 AES-256-CBC 和独立的 HMAC-SHA256 密钥，先认证再解密。</summary>
public static class AESUtil
{
    private const string Prefix = "VNS2:";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static bool IsAuthenticatedFormat(string value) =>
        value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

    private static byte[] RequireBytes(string value, int count)
    {
        var bytes = Utf8.GetBytes(value ?? "");
        if (bytes.Length != count)
            throw new InvalidOperationException($"存档密钥或旧档 IV 必须是 {count} 个 UTF-8 字节。");
        return bytes;
    }

    // 从同一随机主密钥分别派生加密和认证密钥，避免与旧版 CBC 共用工作密钥。
    private static byte[] Derive(byte[] key, string purpose)
    {
        using (var hmac = new HMACSHA256(key))
            return hmac.ComputeHash(Utf8.GetBytes(Prefix + purpose));
    }

    private static byte[] Tag(byte[] key, string payload)
    {
        using (var hmac = new HMACSHA256(Derive(key, "authentication")))
            return hmac.ComputeHash(Utf8.GetBytes(payload));
    }

    public static string Encrypt(string plainText) => Encrypt(plainText, VNProjectConfig.Instance.Key);

    internal static string Encrypt(string plainText, string secret)
    {
        byte[] key = RequireBytes(secret, 32);
        using (var aes = Aes.Create())
        {
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = Derive(key, "encryption");
            aes.GenerateIV();
            using (var encryptor = aes.CreateEncryptor())
            {
                var input = Utf8.GetBytes(plainText);
                var cipher = encryptor.TransformFinalBlock(input, 0, input.Length);
                string payload = Prefix + Convert.ToBase64String(aes.IV) + ":" + Convert.ToBase64String(cipher);
                return payload + ":" + Convert.ToBase64String(Tag(key, payload));
            }
        }
    }

    public static string Decrypt(string value)
    {
        var config = VNProjectConfig.Instance;
        return Decrypt(value, config.Key, config.IV, config.AllowLegacySaveImport);
    }

    internal static string Decrypt(string value, string secret, string oldIV, bool allowLegacy)
    {
        if (string.IsNullOrEmpty(value)) return null;
        try
        {
            var parts = value.Split(':');
            byte[] key, iv, cipher;
            if (IsAuthenticatedFormat(value))
            {
                if (parts.Length != 4) return null;
                key = RequireBytes(secret, 32);
                byte[] tag = Convert.FromBase64String(parts[3]);
                byte[] expected = Tag(key, value.Substring(0, value.LastIndexOf(':')));
                if (!CryptographicOperations.FixedTimeEquals(expected, tag)) return null;
                iv = Convert.FromBase64String(parts[1]);
                cipher = Convert.FromBase64String(parts[2]);
                key = Derive(key, "encryption");
            }
            else
            {
                if (!allowLegacy || parts.Length > 2 || string.IsNullOrEmpty(secret)) return null;
                // 仅旧档沿用原版本按字符补齐的配置约定。
                key = RequireBytes(secret.PadRight(32).Substring(0, 32), 32);
                if (parts.Length == 1 && string.IsNullOrEmpty(oldIV)) return null;
                iv = parts.Length == 1 ? RequireBytes(oldIV.PadRight(16).Substring(0, 16), 16)
                                      : Convert.FromBase64String(parts[0]);
                cipher = Convert.FromBase64String(parts[parts.Length - 1]);
            }
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (var decryptor = aes.CreateDecryptor(key, iv))
                    return Utf8.GetString(decryptor.TransformFinalBlock(cipher, 0, cipher.Length));
            }
        }
        catch (Exception e) when (e is FormatException || e is CryptographicException ||
                                  e is InvalidOperationException || e is ArgumentException)
        {
            return null;
        }
    }
}
