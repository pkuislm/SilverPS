#nullable enable

using System.Text;
using SilverPalace.Http;

namespace SilverPalace.Capture;

/// <summary>
/// Configuration for the local Lys capture gateway. Only explicitly configured
/// routes can be reached; this is deliberately not an open HTTP proxy.
/// </summary>
public sealed class CaptureOptions
{
    public const string SectionName = "Capture";
    public const int DefaultMaxRequestBytes = 4 * 1024 * 1024;
    public const int DefaultMaxResponseBytes = 8 * 1024 * 1024;

    public bool Enabled { get; set; } = true;

    /// <summary>Directory used for captured records. Empty means &lt;data&gt;/capture.</summary>
    public string? DataDirectory { get; set; }

    public int MaxRequestBytes { get; set; } = DefaultMaxRequestBytes;
    public int MaxResponseBytes { get; set; } = DefaultMaxResponseBytes;
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxRecords { get; set; } = 2000;
    /// <summary>Use the system HTTP proxy for upstream calls. Disabled by default to avoid looping through Charles.</summary>
    public bool UseProxy { get; set; }
    public Dictionary<string, CaptureRouteOptions> Routes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public void Validate()
    {
        if (MaxRequestBytes is < 1024 or > 32 * 1024 * 1024)
            throw new ArgumentException("Capture:MaxRequestBytes must be in 1024..33554432.");
        if (MaxResponseBytes is < 1024 or > 64 * 1024 * 1024)
            throw new ArgumentException("Capture:MaxResponseBytes must be in 1024..67108864.");
        if (TimeoutSeconds is < 1 or > 600)
            throw new ArgumentException("Capture:TimeoutSeconds must be in 1..600.");
        if (MaxRecords is < 0 or > 100000)
            throw new ArgumentException("Capture:MaxRecords must be in 0..100000.");

        foreach (var pair in Routes)
        {
            var name = pair.Key;
            if (name.Length is < 1 or > 32 ||
                !char.IsAsciiLetter(name[0]) ||
                !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                throw new ArgumentException($"Capture route name '{name}' must match [A-Za-z][A-Za-z0-9_-]{{0,31}}.");
            if (name.Equals("raw", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("api", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Capture route name '{name}' is reserved.");
            pair.Value.Validate(name);
        }
    }
}

/// <summary>A single upstream destination. Setting a profile or a server key enables Lys sealing.</summary>
public sealed class CaptureRouteOptions
{
    public string BaseUrl { get; set; } = "";

    /// <summary>Built-in Lys key profile (LaunchServer, AccountServer, PaymentServer or ClientSupport). Null with a server key supplies a custom profile.</summary>
    public LysCryptoProfile? Profile { get; set; }

    /// <summary>Overrides Lys-Service / the HMAC service component for custom or new server profiles.</summary>
    public string? Service { get; set; }

    /// <summary>Optional Base64 P-256 SPKI server public key, overriding the profile's embedded key.</summary>
    public string? ServerPublicKeyBase64 { get; set; }

    /// <summary>Optional UTF-8/ASCII signing key override. The launcher's default key is used when omitted.</summary>
    public string? SignKeyAscii { get; set; }

    public bool UsesLys => Profile is not null || !string.IsNullOrWhiteSpace(ServerPublicKeyBase64);

    public string? ProfileName => UsesLys
        ? (Profile?.ToString() ?? "Custom")
        : null;

    internal string EffectiveService => Service ?? Profile switch
    {
        LysCryptoProfile.LaunchServer => LysCryptoConstants.LaunchService,
        LysCryptoProfile.AccountServer => LysCryptoConstants.AccountService,
        LysCryptoProfile.PaymentServer => LysCryptoConstants.PaymentService,
        LysCryptoProfile.ClientSupport => LysCryptoConstants.ClientSupportService,
        _ => "",
    };

    internal byte[]? EffectiveSignKey() => SignKeyAscii is null ? null : Encoding.UTF8.GetBytes(SignKeyAscii);

    internal void Validate(string routeName)
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(baseUri.Host) ||
            !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Fragment) ||
            !string.IsNullOrEmpty(baseUri.Query))
            throw new ArgumentException($"Capture route '{routeName}' needs an absolute http(s) BaseUrl without credentials, query or fragment.");

        if (UsesLys)
        {
            if (string.IsNullOrWhiteSpace(EffectiveService))
                throw new ArgumentException($"Capture route '{routeName}' needs Service for a custom Lys profile.");
            if (SignKeyAscii is { Length: 0 })
                throw new ArgumentException($"Capture route '{routeName}' SignKeyAscii must not be empty.");
            if (!string.IsNullOrWhiteSpace(ServerPublicKeyBase64))
            {
                try
                {
                    byte[] spki = Convert.FromBase64String(ServerPublicKeyBase64.Trim());
                    LysCryptoSession.ValidateP256Spki(spki);
                }
                catch (Exception error) when (error is FormatException or System.Security.Cryptography.CryptographicException)
                {
                    throw new ArgumentException($"Capture route '{routeName}' ServerPublicKeyBase64 is not a valid P-256 SPKI public key: {error.Message}");
                }
            }
        }
    }
}
