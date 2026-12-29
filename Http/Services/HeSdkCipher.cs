using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SilverPalace.Http.Services;

public static class HeSdkCipher
{
    public const string DefaultAesKeyAscii = "vs0U9Jo1Iz3TpEfnTORHm7Eh";
    public const string DefaultAesIvAscii = "1aORFg5tC2AT5MBM";

    private static readonly byte[] Aes192Key = Encoding.ASCII.GetBytes(DefaultAesKeyAscii);
    private static readonly byte[] Aes192Iv = Encoding.ASCII.GetBytes(DefaultAesIvAscii);

    public static bool TryDecryptFormData(string rawData, bool gunzip, out string plaintext)
    {
        plaintext = "";
        if (string.IsNullOrWhiteSpace(rawData)) return false;
        var candidate = rawData.Trim();
        try
        {
            var cipher = Convert.FromBase64String(candidate);
            using var aes = Aes.Create();
            aes.Key = Aes192Key;
            aes.IV = Aes192Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            var raw = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
            if (gunzip)
            {
                using var input = new MemoryStream(raw);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                raw = output.ToArray();
            }
            plaintext = Encoding.UTF8.GetString(raw);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or InvalidDataException)
        {
            return false;
        }
    }

    public static string EncryptData(string plaintextJson, bool gzip = false)
    {
        var raw = Encoding.UTF8.GetBytes(plaintextJson);
        if (gzip)
        {
            using var output = new MemoryStream();
            using (var stream = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
                stream.Write(raw, 0, raw.Length);
            raw = output.ToArray();
        }
        using var aes = Aes.Create();
        aes.Key = Aes192Key;
        aes.IV = Aes192Iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        var cipher = encryptor.TransformFinalBlock(raw, 0, raw.Length);
        return Convert.ToBase64String(cipher);
    }

    public static string EncryptCubePayload(string cubeKey, string timestamp, string plaintextJson)
    {
        var key = Encoding.UTF8.GetBytes(cubeKey);
        var iv = MD5.HashData(Encoding.UTF8.GetBytes(timestamp + cubeKey));
        var raw = Encoding.UTF8.GetBytes(plaintextJson);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        return Convert.ToBase64String(encryptor.TransformFinalBlock(raw, 0, raw.Length));
    }

    public static bool TryDecryptCubePayload(string cubeKey, string timestamp, string base64Cipher, out string plaintext)
    {
        plaintext = "";
        if (string.IsNullOrWhiteSpace(cubeKey) || string.IsNullOrWhiteSpace(timestamp) ||
            string.IsNullOrWhiteSpace(base64Cipher))
            return false;
        try
        {
            var key = Encoding.UTF8.GetBytes(cubeKey);
            var iv = MD5.HashData(Encoding.UTF8.GetBytes(timestamp + cubeKey));
            var cipher = Convert.FromBase64String(base64Cipher.Trim());
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var decryptor = aes.CreateDecryptor();
            var raw = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
            plaintext = Encoding.UTF8.GetString(raw);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public static string ComputeCubeSign(string sortedQueryWithoutSign, string rawBody, string cubeKey)
    {
        var data = Encoding.UTF8.GetBytes(sortedQueryWithoutSign + rawBody + cubeKey);
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }
}
