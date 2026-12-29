#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SilverPalace.Http;

/// <summary>
/// Built-in backend crypto profiles defined in <c>launchbase_dynamic.dll</c>.
/// </summary>
public enum LysCryptoProfile
{
    /// <summary>
    /// <c>HeCryptoLaunchManager</c> (<c>Lys-Service: launch-server</c>, pubkey <c>0x1802451D0</c>),
    /// used for launcher resource/update APIs such as <c>/api/v2/launch/getGameDataV7</c>.
    /// </summary>
    LaunchServer,

    /// <summary>
    /// <c>HeCryptoAccountManager</c> (<c>Lys-Service: app</c>, pubkey <c>0x180245280</c>),
    /// used for login/account APIs under <c>https://loginapi.leyuansu.com/v3</c>
    /// (e.g. <c>/api/v3/safeLogin</c>, <c>/api/v3/fetchCurrentToken</c>, <c>/api/v3/risk/checkAccount</c>,
    /// <c>/api/v3/passport/identity-token/issue</c>).
    /// </summary>
    AccountServer,

    /// <summary>
    /// Game-client payment APIs (<c>Lys-Service: payment-app</c>, <c>https://payapi.leyuansu.com</c>).
    /// Shares the P-256 SPKI server public key with <see cref="AccountServer"/>.
    /// </summary>
    PaymentServer,

    /// <summary>
    /// Game-client support/localization APIs (<c>Lys-Service: client-support</c>, <c>https://client-support.happyelements.cn</c>).
    /// </summary>
    ClientSupport,
}

/// <summary>
/// Encrypted HTTP request bundle produced by <see cref="LysCryptoSession.EncryptRequest(ReadOnlySpan{byte}, string?, string?)"/>.
/// Matches the wire format used by <c>SilverPalaceLauncherCN.exe</c> (<c>sub_14002EE80</c>) and
/// <c>launchbase_dynamic.dll</c> (<c>HeCryptoLaunchManager</c> / <c>HeCryptoAccountManager</c> / <c>hecrypto::Session</c>).
/// </summary>
public sealed class LysEncryptedRequest
{
    public LysEncryptedRequest(
        byte[] rawCiphertext,
        string bodyBase64,
        string clientPublicKeyBase64,
        string sign,
        string timestamp,
        string nonce,
        string service)
    {
        RawCiphertext = rawCiphertext;
        BodyBase64 = bodyBase64;
        ClientPublicKeyBase64 = clientPublicKeyBase64;
        Sign = sign;
        Timestamp = timestamp;
        Nonce = nonce;
        Service = service;
    }

    /// <summary>
    /// Raw binary payload before Base64 encoding: <c>Nonce(12B) || Ciphertext || GCM_Tag(16B)</c>.
    /// Request <c>Lys-Sign</c> is computed over these raw bytes.
    /// </summary>
    public byte[] RawCiphertext { get; }

    /// <summary>
    /// Standard Base64 encoding of <see cref="RawCiphertext"/>, sent directly as the HTTP POST body.
    /// </summary>
    public string BodyBase64 { get; }

    public string ClientPublicKeyBase64 { get; }
    public string Sign { get; }
    public string Timestamp { get; }
    public string Nonce { get; }
    public string Service { get; }

    /// <summary>
    /// HTTP headers injected by <c>sub_14002EE80</c> (excluding <c>Content-Type</c>, which belongs on <see cref="HttpContent"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers
    {
        get
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [LysCryptoConstants.HeaderClientPub] = ClientPublicKeyBase64,
                [LysCryptoConstants.HeaderService] = Service,
                [LysCryptoConstants.HeaderRequestBase64Encoded] = "true",
            };
            if (!string.IsNullOrEmpty(Sign))
            {
                headers[LysCryptoConstants.HeaderSign] = Sign;
                headers[LysCryptoConstants.HeaderTimestamp] = Timestamp;
                headers[LysCryptoConstants.HeaderNonce] = Nonce;
            }
            return headers;
        }
    }

    /// <summary>
    /// Applies all required LysCrypto headers and Base64-encoded request body to an <see cref="HttpRequestMessage"/>.
    /// </summary>
    public void ApplyTo(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);

        request.Headers.Remove(LysCryptoConstants.HeaderClientPub);
        request.Headers.Remove(LysCryptoConstants.HeaderSign);
        request.Headers.Remove(LysCryptoConstants.HeaderTimestamp);
        request.Headers.Remove(LysCryptoConstants.HeaderNonce);
        request.Headers.Remove(LysCryptoConstants.HeaderService);
        request.Headers.Remove(LysCryptoConstants.HeaderRequestBase64Encoded);

        request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderClientPub, ClientPublicKeyBase64);
        if (!string.IsNullOrEmpty(Sign))
        {
            request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderSign, Sign);
            request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderTimestamp, Timestamp);
            request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderNonce, Nonce);
        }
        request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderService, Service);
        request.Headers.TryAddWithoutValidation(LysCryptoConstants.HeaderRequestBase64Encoded, "true");

        var content = new StringContent(BodyBase64, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Content = content;
    }
}

/// <summary>
/// Constants extracted from <c>SilverPalaceLauncherCN.exe</c> and <c>launchbase_dynamic.dll</c>.
/// </summary>
public static class LysCryptoConstants
{
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int P256SpkiDerLength = 91;

    /// <summary>
    /// Service name returned by <c>HeCryptoLaunchManager</c> (<c>launchbase_dynamic.dll @ 0x1800C1220 -&gt; 0x180245330</c>).
    /// </summary>
    public const string LaunchService = "launch-server";

    /// <summary>
    /// Service name returned by <c>HeCryptoAccountManager</c> (<c>launchbase_dynamic.dll @ 0x1800C1210 -&gt; 0x180245340</c>).
    /// </summary>
    public const string AccountService = "app";

    /// <summary>
    /// Service name sent by the game client for payment APIs (<c>https://payapi.leyuansu.com</c>).
    /// </summary>
    public const string PaymentService = "payment-app";

    /// <summary>
    /// Service name sent by the game client for client-support/localization APIs (<c>https://client-support.happyelements.cn</c>).
    /// </summary>
    public const string ClientSupportService = "client-support";

    /// <summary>
    /// P-256 SPKI Base64 server public key observed for <c>Lys-Service: client-support</c>.
    /// </summary>
    public const string ClientSupportServerPubKeyBase64 =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfGf4skNGnut0nuR7TzXXLpHQ+j0Os/80IxyClevqR5Pk6XQk4dHN6inrmgZ4yUtX1rKk/cSMmbNOK4yEnu7Kaw==";

    /// <summary>
    /// 32-byte ASCII HMAC-SHA256 signing key passed verbatim to <c>HeCrypto::SetSignKey</c>
    /// (<c>SilverPalaceLauncherCN.exe @ 0x140241E40</c>, shared by both Launch and Account managers).
    /// </summary>
    public const string DefaultSignKeyAscii = "dnMwVTlKbzFJejNUcEVmblRPUkhtN0Vo";

    /// <summary>
    /// Base64-encoded 24-byte AES-192-CBC key used by <c>launchbase_dynamic.dll</c>
    /// (<c>0x1800C0AA0</c> and <c>0x1800C0450</c>) to decrypt embedded server P-256 public keys.
    /// </summary>
    public const string EmbeddedServerPubKeyAesKeyBase64 = "dnMwVTlKbzFJejNUcEVmblRPUkhtN0Vo";

    /// <summary>
    /// Base64-encoded 16-byte AES-192-CBC IV used by <c>launchbase_dynamic.dll</c>
    /// (<c>0x1800C0AA0</c> and <c>0x1800C0450</c>).
    /// </summary>
    public const string EmbeddedServerPubKeyAesIvBase64 = "MWFPUkZnNXRDMkFUNU1CTQ==";

    /// <summary>
    /// AES-192-CBC encrypted <c>HeCryptoLaunchManager</c> (<c>launch-server</c>) P-256 SPKI Base64 public key
    /// (<c>launchbase_dynamic.dll @ 0x1802451D0</c>, length 172).
    /// </summary>
    public const string EmbeddedLaunchServerPubKeyCiphertextBase64 =
        "U0x0DZaars4PhUrm+q9lnqCa+KuGPi0ThM3JpEi9gKgQnveKSBh5xtFpeVakrj6tikGoyRqtR2yeeZoRgUHhmbgJ8Yv6Ccq7Di+kw6kYH8ZzpxZYcYtQIgqCqZF0hHiAn5KbuOHoifamkiceXgVaMfVr07SywxAjt1x8TBgt7nw=";

    /// <summary>
    /// AES-192-CBC encrypted <c>HeCryptoAccountManager</c> (<c>app</c> / <c>loginapi.leyuansu.com/v3</c>)
    /// P-256 SPKI Base64 public key (<c>launchbase_dynamic.dll @ 0x180245280</c>, length 172).
    /// </summary>
    public const string EmbeddedAccountServerPubKeyCiphertextBase64 =
        "U0x0DZaars4PhUrm+q9lnqCa+KuGPi0ThM3JpEi9gKgU2UfZE1uznepktNQFom13l0GBCV2ggd4Gz9rvQZojOMg/mBjeOJNV0BCeYDBeEmAozlmGFM6FuR1DATA5097gQ8rdiW08HADIYuizDZsSfUKeDKz0HrpDBleVVSKO/+E=";

    public const string HeaderClientPub = "Lys-Client-Pub";
    public const string HeaderSign = "Lys-Sign";
    public const string HeaderTimestamp = "Lys-Timestamp";
    public const string HeaderNonce = "Lys-Nonce";
    public const string HeaderService = "Lys-Service";
    public const string HeaderRequestBase64Encoded = "lys-request-base64encoded";

    /// <summary>
    /// 26-byte ASN.1 DER SubjectPublicKeyInfo prefix for NIST P-256 (<c>secp256r1</c> / <c>prime256v1</c>),
    /// matching <c>launchbase_dynamic.dll @ 0x1802CFAF8</c>.
    /// </summary>
    public static ReadOnlySpan<byte> P256SpkiPrefix => new byte[]
    {
        0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86,
        0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A,
        0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07, 0x03,
        0x42, 0x00,
    };

    /// <summary>
    /// Decrypts an AES-192-CBC encrypted server P-256 SPKI Base64 public key from <c>launchbase_dynamic.dll</c>.
    /// </summary>
    public static string DecryptEmbeddedServerPublicKeyBase64(string encryptedPubKeyCiphertextBase64)
    {
        if (string.IsNullOrWhiteSpace(encryptedPubKeyCiphertextBase64))
            throw new ArgumentException("Encrypted server public key must not be empty.", nameof(encryptedPubKeyCiphertextBase64));

        byte[] key = Convert.FromBase64String(EmbeddedServerPubKeyAesKeyBase64);
        byte[] iv = Convert.FromBase64String(EmbeddedServerPubKeyAesIvBase64);
        byte[] ciphertext = Convert.FromBase64String(encryptedPubKeyCiphertextBase64.Trim());

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using ICryptoTransform decryptor = aes.CreateDecryptor();
        byte[] plaintextBytes = decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
        string pubKeyBase64 = Encoding.ASCII.GetString(plaintextBytes).Trim();

        if (!pubKeyBase64.StartsWith("MFkw", StringComparison.Ordinal))
        {
            throw new CryptographicException("Decrypted server public key does not start with expected P-256 SPKI prefix 'MFkw'.");
        }

        return pubKeyBase64;
    }

    /// <summary>
    /// Decrypts the <c>HeCryptoLaunchManager</c> (<c>launch-server</c>) static P-256 SPKI Base64 public key.
    /// </summary>
    public static string DecryptEmbeddedLaunchServerPublicKeyBase64() =>
        DecryptEmbeddedServerPublicKeyBase64(EmbeddedLaunchServerPubKeyCiphertextBase64);

    /// <summary>
    /// Decrypts the <c>HeCryptoAccountManager</c> (<c>app</c> / loginapi) static P-256 SPKI Base64 public key.
    /// </summary>
    public static string DecryptEmbeddedAccountServerPublicKeyBase64() =>
        DecryptEmbeddedServerPublicKeyBase64(EmbeddedAccountServerPubKeyCiphertextBase64);
}

/// <summary>
/// Client-side LysCrypto session implementing ECDH (P-256) + SHA-256 + AES-256-GCM + HMAC-SHA256
/// for encrypting HTTP POST request bodies and verifying/decrypting HTTP responses.
/// Supports both <c>HeCryptoLaunchManager</c> (<c>launch-server</c>) and <c>HeCryptoAccountManager</c> (<c>app</c>).
/// </summary>
public sealed class LysCryptoSession : IDisposable
{
    private readonly byte[] _sessionKey;
    private readonly byte[] _signKey;
    private bool _disposed;

    /// <summary>
    /// Creates a new session by performing ephemeral ECDH (NIST P-256) against <paramref name="serverPublicKeySpkiBase64"/>
    /// and deriving <c>session_key = SHA256(shared_secret)</c>.
    /// </summary>
    /// <param name="serverPublicKeySpkiBase64">Base64-encoded 91-byte DER SPKI P-256 server public key.</param>
    /// <param name="service">Logical service name sent in <c>Lys-Service</c> and included in HMAC input.</param>
    /// <param name="signKeyBytes">Raw HMAC-SHA256 signing key bytes. Defaults to the 32-byte ASCII <see cref="LysCryptoConstants.DefaultSignKeyAscii"/>.</param>
    public LysCryptoSession(
        string serverPublicKeySpkiBase64,
        string service = LysCryptoConstants.LaunchService,
        byte[]? signKeyBytes = null)
    {
        if (string.IsNullOrWhiteSpace(serverPublicKeySpkiBase64))
            throw new ArgumentException("Server public key must not be empty.", nameof(serverPublicKeySpkiBase64));
        if (string.IsNullOrWhiteSpace(service))
            throw new ArgumentException("Service name must not be empty.", nameof(service));

        byte[] serverSpkiDer = Convert.FromBase64String(serverPublicKeySpkiBase64.Trim());
        ValidateP256Spki(serverSpkiDer);

        using var serverEcdh = ECDiffieHellman.Create();
        serverEcdh.ImportSubjectPublicKeyInfo(serverSpkiDer, out int bytesRead);
        if (bytesRead != serverSpkiDer.Length)
            throw new CryptographicException("Server public key contained trailing bytes.");

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] clientSpkiDer = clientEcdh.ExportSubjectPublicKeyInfo();
        ValidateP256Spki(clientSpkiDer);

        byte[] sharedSecret = clientEcdh.DeriveRawSecretAgreement(serverEcdh.PublicKey);
        try
        {
            _sessionKey = SHA256.HashData(sharedSecret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
        }

        ClientPublicKeyBase64 = Convert.ToBase64String(clientSpkiDer);
        Service = service;
        _signKey = signKeyBytes is not null
            ? (byte[])signKeyBytes.Clone()
            : Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii);
    }

    /// <summary>
    /// Creates a session initialized from an already-known 32-byte AES-256 session key
    /// (for example, when testing with a known session key).
    /// </summary>
    public LysCryptoSession(
        ReadOnlySpan<byte> sessionKey,
        string clientPublicKeyBase64,
        string service = LysCryptoConstants.LaunchService,
        byte[]? signKeyBytes = null)
    {
        if (sessionKey.Length != 32)
            throw new ArgumentException("AES-256 session key must be exactly 32 bytes.", nameof(sessionKey));
        if (string.IsNullOrWhiteSpace(service))
            throw new ArgumentException("Service name must not be empty.", nameof(service));

        _sessionKey = sessionKey.ToArray();
        ClientPublicKeyBase64 = clientPublicKeyBase64 ?? string.Empty;
        Service = service;
        _signKey = signKeyBytes is not null
            ? (byte[])signKeyBytes.Clone()
            : Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii);
    }

    /// <summary>
    /// Creates a session for the specified built-in profile.
    /// </summary>
    public static LysCryptoSession Create(LysCryptoProfile profile) => profile switch
    {
        LysCryptoProfile.LaunchServer => CreateLaunchServerSession(),
        LysCryptoProfile.AccountServer => CreateAccountServerSession(),
        LysCryptoProfile.PaymentServer => CreatePaymentServerSession(),
        LysCryptoProfile.ClientSupport => CreateClientSupportSession(),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown LysCryptoProfile."),
    };

    /// <summary>
    /// Convenience factory for <c>HeCryptoLaunchManager</c> (<c>service = "launch-server"</c>,
    /// e.g. <c>/api/v2/launch/getGameDataV7</c>).
    /// </summary>
    public static LysCryptoSession CreateLaunchServerSession()
    {
        string serverPubKeyBase64 = LysCryptoConstants.DecryptEmbeddedLaunchServerPublicKeyBase64();
        return new LysCryptoSession(serverPubKeyBase64, LysCryptoConstants.LaunchService);
    }

    /// <summary>
    /// Convenience factory for <c>HeCryptoAccountManager</c> (<c>service = "app"</c>,
    /// e.g. <c>https://loginapi.leyuansu.com/v3/api/v3/fetchCurrentToken</c> and other login endpoints).
    /// </summary>
    public static LysCryptoSession CreateAccountServerSession()
    {
        string serverPubKeyBase64 = LysCryptoConstants.DecryptEmbeddedAccountServerPublicKeyBase64();
        return new LysCryptoSession(serverPubKeyBase64, LysCryptoConstants.AccountService);
    }

    /// <summary>
    /// Convenience factory for game-client payment APIs (<c>service = "payment-app"</c>).
    /// </summary>
    public static LysCryptoSession CreatePaymentServerSession()
    {
        string serverPubKeyBase64 = LysCryptoConstants.DecryptEmbeddedAccountServerPublicKeyBase64();
        return new LysCryptoSession(serverPubKeyBase64, LysCryptoConstants.PaymentService);
    }

    /// <summary>
    /// Convenience factory for game-client support/localization APIs (<c>service = "client-support"</c>).
    /// </summary>
    public static LysCryptoSession CreateClientSupportSession() =>
        new(LysCryptoConstants.ClientSupportServerPubKeyBase64, LysCryptoConstants.ClientSupportService);

    public string ClientPublicKeyBase64 { get; }
    public string Service { get; }

    /// <summary>
    /// Returns a copy of the 32-byte AES-256-GCM session key.
    /// </summary>
    public byte[] ExportSessionKey()
    {
        ThrowIfDisposed();
        return (byte[])_sessionKey.Clone();
    }

    /// <summary>
    /// Encrypts a UTF-8 JSON request body and optionally signs the raw ciphertext according to <c>sub_14002EE80</c>.
    /// </summary>
    public LysEncryptedRequest EncryptRequest(string plaintextJson, string? timestamp = null, string? nonce = null,
        bool includeSignature = true)
    {
        ArgumentNullException.ThrowIfNull(plaintextJson);
        return EncryptRequest(Encoding.UTF8.GetBytes(plaintextJson), timestamp, nonce, includeSignature);
    }

    /// <summary>
    /// Encrypts plaintext request bytes with AES-256-GCM (<c>Nonce(12B) || Ciphertext || Tag(16B)</c>),
    /// optionally computes <c>Lys-Sign</c> over the raw binary ciphertext, and Base64-encodes the HTTP body.
    /// </summary>
    public LysEncryptedRequest EncryptRequest(ReadOnlySpan<byte> plaintext, string? timestamp = null, string? nonce = null,
        bool includeSignature = true)
    {
        ThrowIfDisposed();

        byte[] rawCipher = EncryptAesGcm(_sessionKey, plaintext);
        string ts = "";
        string nc = "";
        string sign = "";
        if (includeSignature)
        {
            ts = string.IsNullOrEmpty(timestamp)
                ? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()
                : timestamp;
            nc = string.IsNullOrEmpty(nonce)
                ? Guid.NewGuid().ToString("D")
                : nonce;
            sign = ComputeSign(_signKey, Service, ts, nc, rawCipher);
        }
        string bodyBase64 = Convert.ToBase64String(rawCipher);

        return new LysEncryptedRequest(
            rawCiphertext: rawCipher,
            bodyBase64: bodyBase64,
            clientPublicKeyBase64: ClientPublicKeyBase64,
            sign: sign,
            timestamp: ts,
            nonce: nc,
            service: Service);
    }

    /// <summary>
    /// Verifies (when <paramref name="responseSignHeader"/> is present) and decrypts a Base64-encoded
    /// encrypted response payload (<c>ret</c> or <c>data</c> field), matching <c>HeSDKTools::decryptLysResponse</c> (<c>sub_14001A8E0</c>).
    /// </summary>
    /// <param name="encryptedPayloadBase64">Base64 string extracted from the outer JSON <c>ret</c>/<c>data</c> field.</param>
    /// <param name="responseSignHeader">Value of the HTTP response <c>Lys-Sign</c> header, if present.</param>
    /// <param name="requestTimestamp">The <c>Lys-Timestamp</c> sent on the corresponding request.</param>
    /// <param name="requestNonce">The <c>Lys-Nonce</c> sent on the corresponding request.</param>
    /// <param name="requireSignature">If <c>true</c>, throws when <paramref name="responseSignHeader"/> is missing; default <c>false</c> matches the launcher's skip-when-missing behavior.</param>
    public byte[] DecryptResponsePayload(
        string encryptedPayloadBase64,
        string? responseSignHeader,
        string requestTimestamp,
        string requestNonce,
        bool requireSignature = false)
    {
        ThrowIfDisposed();

        if (string.IsNullOrEmpty(encryptedPayloadBase64))
            throw new ArgumentException("Encrypted response payload must not be empty.", nameof(encryptedPayloadBase64));

        if (!string.IsNullOrEmpty(responseSignHeader))
        {
            byte[] payloadUtf8 = Encoding.UTF8.GetBytes(encryptedPayloadBase64);
            if (!VerifySign(_signKey, Service, requestTimestamp, requestNonce, payloadUtf8, responseSignHeader))
            {
                throw new CryptographicException("Lys-Sign verification failed for response payload.");
            }
        }
        else if (requireSignature)
        {
            throw new CryptographicException("Response is missing the required Lys-Sign header.");
        }

        byte[] rawCipher = Convert.FromBase64String(encryptedPayloadBase64);
        return DecryptAesGcm(_sessionKey, rawCipher);
    }

    /// <summary>
    /// Convenience overload returning the decrypted response payload as a UTF-8 string.
    /// </summary>
    public string DecryptResponsePayloadAsString(
        string encryptedPayloadBase64,
        string? responseSignHeader,
        string requestTimestamp,
        string requestNonce,
        bool requireSignature = false)
    {
        byte[] plaintext = DecryptResponsePayload(
            encryptedPayloadBase64,
            responseSignHeader,
            requestTimestamp,
            requestNonce,
            requireSignature);
        return Encoding.UTF8.GetString(plaintext);
    }

    /// <summary>
    /// Parses the outer JSON response (<c>sub_14015F4F0</c> + <c>sub_14001AD00</c>), optionally checks <c>code == 0</c>,
    /// extracts <c>"ret"</c> (falling back to <c>"data"</c>), verifies <c>Lys-Sign</c>, and decrypts to UTF-8 JSON.
    /// </summary>
    public string DecryptResponseJson(
        string responseBodyJson,
        string? responseSignHeader,
        string requestTimestamp,
        string requestNonce,
        bool requireCodeZero = true,
        bool requireSignature = false)
    {
        ThrowIfDisposed();

        if (string.IsNullOrWhiteSpace(responseBodyJson))
            throw new ArgumentException("Response JSON must not be empty.", nameof(responseBodyJson));

        using JsonDocument doc = JsonDocument.Parse(responseBodyJson);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Response body root is not a JSON object.");

        if (requireCodeZero &&
            root.TryGetProperty("code", out JsonElement codeEl) &&
            codeEl.ValueKind == JsonValueKind.Number &&
            codeEl.TryGetInt32(out int code) &&
            code != 0)
        {
            throw new InvalidOperationException($"Server returned non-zero response code: {code}.");
        }

        string? encryptedPayload = null;
        if (root.TryGetProperty("ret", out JsonElement retEl) && retEl.ValueKind == JsonValueKind.String)
        {
            string? val = retEl.GetString();
            if (!string.IsNullOrEmpty(val))
                encryptedPayload = val;
        }

        if (string.IsNullOrEmpty(encryptedPayload) &&
            root.TryGetProperty("data", out JsonElement dataEl) &&
            dataEl.ValueKind == JsonValueKind.String)
        {
            string? val = dataEl.GetString();
            if (!string.IsNullOrEmpty(val))
                encryptedPayload = val;
        }

        if (string.IsNullOrEmpty(encryptedPayload))
            throw new InvalidDataException("Response JSON contains neither a non-empty 'ret' nor 'data' string field.");

        return DecryptResponsePayloadAsString(
            encryptedPayload,
            responseSignHeader,
            requestTimestamp,
            requestNonce,
            requireSignature);
    }

    /// <summary>
    /// Computes <c>hex(HMAC-SHA256(signKey, $"{service}\n{timestamp}\n{nonce}\n{hex(SHA256(body))}"))</c>.
    /// </summary>
    public string Sign(string timestamp, string nonce, ReadOnlySpan<byte> body)
    {
        ThrowIfDisposed();
        return ComputeSign(_signKey, Service, timestamp, nonce, body);
    }

    /// <summary>
    /// Verifies a 64-character hexadecimal <c>Lys-Sign</c> value in constant time.
    /// </summary>
    public bool Verify(string timestamp, string nonce, ReadOnlySpan<byte> body, string signatureHex)
    {
        ThrowIfDisposed();
        return VerifySign(_signKey, Service, timestamp, nonce, body, signatureHex);
    }

    public static string ComputeSign(
        ReadOnlySpan<byte> signKey,
        string service,
        string timestamp,
        string nonce,
        ReadOnlySpan<byte> body)
    {
        byte[] bodyHash = SHA256.HashData(body);
        string bodyHashHex = Convert.ToHexString(bodyHash).ToLowerInvariant();
        string signingInput = $"{service}\n{timestamp}\n{nonce}\n{bodyHashHex}";
        byte[] mac = HMACSHA256.HashData(signKey, Encoding.UTF8.GetBytes(signingInput));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool VerifySign(
        ReadOnlySpan<byte> signKey,
        string service,
        string timestamp,
        string nonce,
        ReadOnlySpan<byte> body,
        string expectedSignatureHex)
    {
        if (string.IsNullOrEmpty(expectedSignatureHex) || expectedSignatureHex.Length != 64)
            return false;

        string computed = ComputeSign(signKey, service, timestamp, nonce, body);
        byte[] computedBytes = Encoding.ASCII.GetBytes(computed);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expectedSignatureHex.ToLowerInvariant());
        return computedBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(computedBytes, expectedBytes);
    }

    public static byte[] EncryptAesGcm(ReadOnlySpan<byte> sessionKey, ReadOnlySpan<byte> plaintext)
    {
        byte[] output = new byte[LysCryptoConstants.NonceSizeBytes + plaintext.Length + LysCryptoConstants.TagSizeBytes];
        Span<byte> nonce = output.AsSpan(0, LysCryptoConstants.NonceSizeBytes);
        Span<byte> ciphertext = output.AsSpan(LysCryptoConstants.NonceSizeBytes, plaintext.Length);
        Span<byte> tag = output.AsSpan(LysCryptoConstants.NonceSizeBytes + plaintext.Length, LysCryptoConstants.TagSizeBytes);

        RandomNumberGenerator.Fill(nonce);

        using var aesGcm = new AesGcm(sessionKey, LysCryptoConstants.TagSizeBytes);
        aesGcm.Encrypt(nonce, plaintext, ciphertext, tag, ReadOnlySpan<byte>.Empty);
        return output;
    }

    public static byte[] DecryptAesGcm(ReadOnlySpan<byte> sessionKey, ReadOnlySpan<byte> rawCiphertext)
    {
        const int overhead = LysCryptoConstants.NonceSizeBytes + LysCryptoConstants.TagSizeBytes;
        if (rawCiphertext.Length < overhead)
            throw new CryptographicException($"Encrypted payload too short ({rawCiphertext.Length} bytes; minimum is {overhead}).");

        int plaintextLength = rawCiphertext.Length - overhead;
        ReadOnlySpan<byte> nonce = rawCiphertext.Slice(0, LysCryptoConstants.NonceSizeBytes);
        ReadOnlySpan<byte> ciphertext = rawCiphertext.Slice(LysCryptoConstants.NonceSizeBytes, plaintextLength);
        ReadOnlySpan<byte> tag = rawCiphertext.Slice(LysCryptoConstants.NonceSizeBytes + plaintextLength, LysCryptoConstants.TagSizeBytes);

        byte[] plaintext = new byte[plaintextLength];
        using var aesGcm = new AesGcm(sessionKey, LysCryptoConstants.TagSizeBytes);
        aesGcm.Decrypt(nonce, ciphertext, tag, plaintext, ReadOnlySpan<byte>.Empty);
        return plaintext;
    }

    internal static void ValidateP256Spki(ReadOnlySpan<byte> spkiDer)
    {
        if (spkiDer.Length != LysCryptoConstants.P256SpkiDerLength)
            throw new CryptographicException($"Expected {LysCryptoConstants.P256SpkiDerLength}-byte P-256 SPKI DER key, got {spkiDer.Length} bytes.");

        ReadOnlySpan<byte> prefix = LysCryptoConstants.P256SpkiPrefix;
        if (!spkiDer.Slice(0, prefix.Length).SequenceEqual(prefix))
            throw new CryptographicException("Invalid NIST P-256 SubjectPublicKeyInfo DER header.");

        if (spkiDer[prefix.Length] != 0x04)
            throw new CryptographicException("Expected uncompressed EC point (0x04) in P-256 SPKI key.");
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(LysCryptoSession));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(_sessionKey);
        CryptographicOperations.ZeroMemory(_signKey);
    }
}

/// <summary>
/// Server-side helper for handling incoming LysCrypto requests (using a server-owned NIST P-256 keypair).
/// </summary>
public sealed class LysCryptoServer : IDisposable
{
    private readonly ECDiffieHellman _serverKeyPair;
    private readonly byte[] _signKey;
    private bool _disposed;

    public LysCryptoServer(
        ECDiffieHellman serverP256KeyPair,
        string service = LysCryptoConstants.LaunchService,
        byte[]? signKeyBytes = null)
    {
        _serverKeyPair = serverP256KeyPair ?? throw new ArgumentNullException(nameof(serverP256KeyPair));
        Service = service;
        _signKey = signKeyBytes is not null
            ? (byte[])signKeyBytes.Clone()
            : Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii);
    }

    public string Service { get; }

    public byte[] DeriveSessionKey(string clientPublicKeySpkiBase64)
    {
        ThrowIfDisposed();

        byte[] clientSpkiDer = Convert.FromBase64String(clientPublicKeySpkiBase64.Trim());
        LysCryptoSession.ValidateP256Spki(clientSpkiDer);

        using var clientPub = ECDiffieHellman.Create();
        clientPub.ImportSubjectPublicKeyInfo(clientSpkiDer, out int bytesRead);
        if (bytesRead != clientSpkiDer.Length)
            throw new CryptographicException("Client public key contained trailing bytes.");

        byte[] sharedSecret = _serverKeyPair.DeriveRawSecretAgreement(clientPub.PublicKey);
        try
        {
            return SHA256.HashData(sharedSecret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
        }
    }

    /// <summary>
    /// Verifies <c>Lys-Sign</c> and decrypts a Base64-encoded incoming client POST body.
    /// </summary>
    public byte[] DecryptClientRequestBase64(
        string clientPublicKeySpkiBase64,
        string requestBodyBase64,
        string timestamp,
        string nonce,
        string? requestSignHeader,
        out byte[] sessionKey)
    {
        byte[] rawCipher = Convert.FromBase64String(requestBodyBase64.Trim());
        return DecryptClientRequest(
            clientPublicKeySpkiBase64,
            rawCipher,
            timestamp,
            nonce,
            requestSignHeader,
            out sessionKey);
    }

    /// <summary>
    /// Verifies <c>Lys-Sign</c> and decrypts raw incoming client ciphertext (<c>Nonce(12B) || Ciphertext || Tag(16B)</c>).
    /// </summary>
    public byte[] DecryptClientRequest(
        string clientPublicKeySpkiBase64,
        ReadOnlySpan<byte> rawCipher,
        string timestamp,
        string nonce,
        string? requestSignHeader,
        out byte[] sessionKey)
    {
        ThrowIfDisposed();

        if (!string.IsNullOrEmpty(requestSignHeader) &&
            !LysCryptoSession.VerifySign(_signKey, Service, timestamp, nonce, rawCipher, requestSignHeader))
        {
            throw new CryptographicException("Client request Lys-Sign verification failed.");
        }

        sessionKey = DeriveSessionKey(clientPublicKeySpkiBase64);
        return LysCryptoSession.DecryptAesGcm(sessionKey, rawCipher);
    }

    /// <summary>
    /// Encrypts a response payload with the negotiated session key and signs the Base64 payload string.
    /// </summary>
    public (string EncryptedBase64, string ResponseSign) EncryptAndSignResponse(
        ReadOnlySpan<byte> sessionKey,
        ReadOnlySpan<byte> plaintextResponse,
        string requestTimestamp,
        string requestNonce)
    {
        ThrowIfDisposed();

        byte[] rawCipher = LysCryptoSession.EncryptAesGcm(sessionKey, plaintextResponse);
        string encryptedBase64 = Convert.ToBase64String(rawCipher);
        string responseSign = LysCryptoSession.ComputeSign(
            _signKey,
            Service,
            requestTimestamp,
            requestNonce,
            Encoding.UTF8.GetBytes(encryptedBase64));

        return (encryptedBase64, responseSign);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(LysCryptoServer));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _serverKeyPair.Dispose();
        CryptographicOperations.ZeroMemory(_signKey);
    }
}
