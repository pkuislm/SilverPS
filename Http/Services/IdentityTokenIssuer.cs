using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SilverPalace.Database;

namespace SilverPalace.Http.Services;

public sealed class IdentityTokenIssuer(LysKeyRing keyRing, TimeProvider clock)
{
    public const int DefaultExpireDurationSeconds = 86400;

    private static readonly string HeaderBase64Url =
        Base64UrlEncode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));

    public (string IdentityToken, int ExpireDuration) Issue(AccountRecord account, string? channelName = null,
        string appId = "silver")
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var exp = now + DefaultExpireDurationSeconds;
        var extraBytes = Encoding.UTF8.GetBytes($"{{\"sdkUid\":\"{account.SdkUid}\",\"passportId\":{account.PassportId}}}");
        var payload = new SilverPalace.Http.Models.IdentityJwtPayload(
            Sub: account.SdkUid,
            ExtraData: Convert.ToBase64String(extraBytes),
            SdkUid: account.SdkUid,
            AppId: appId,
            ChannelName: string.IsNullOrWhiteSpace(channelName) ? account.ChannelName : channelName.Trim(),
            Exp: exp,
            Iat: now,
            PassportId: account.PassportId);
        var payloadJson = SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(payload, SilverPalace.Serialization.AotJson.Camel);
        var payloadBase64Url = Base64UrlEncode(payloadJson);
        var signingInput = $"{HeaderBase64Url}.{payloadBase64Url}";
        var signingBytes = Encoding.ASCII.GetBytes(signingInput);

        using var ecdsa = keyRing.CreateSigningKey();
        var signature = ecdsa.SignData(signingBytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var token = $"{signingInput}.{Base64UrlEncode(signature)}";
        return (token, DefaultExpireDurationSeconds);
    }

    public bool Verify(string jwt, out JsonDocument? claims)
    {
        claims = null;
        if (string.IsNullOrWhiteSpace(jwt)) return false;
        var parts = jwt.Split('.');
        if (parts.Length != 3) return false;
        try
        {
            var signingBytes = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
            var signature = Base64UrlDecode(parts[2]);
            using var ecdsa = keyRing.CreateSigningKey();
            if (!ecdsa.VerifyData(signingBytes, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return false;
            var payloadJson = Base64UrlDecode(parts[1]);
            claims = JsonDocument.Parse(payloadJson);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
        {
            claims?.Dispose();
            claims = null;
            return false;
        }
    }

    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
