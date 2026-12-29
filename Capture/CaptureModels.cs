#nullable enable

namespace SilverPalace.Capture;

public sealed class CaptureRecord
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Route { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public long DurationMs { get; set; }
    public string Outcome { get; set; } = "pending";
    public string? Error { get; set; }
    public int? HttpStatus { get; set; }
    public CapturedHttpMessage Incoming { get; set; } = new();
    public CapturedExchange? Upstream { get; set; }
    public CapturedLysSession? Session { get; set; }
}

public sealed class CaptureSummary
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Route { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public long DurationMs { get; set; }
    public string Outcome { get; set; } = "";
    public string? Error { get; set; }
    public string Method { get; set; } = "";
    public string Path { get; set; } = "";
    public string UpstreamUrl { get; set; } = "";
    public int? HttpStatus { get; set; }
    public bool Lys { get; set; }
    public bool Decrypted { get; set; }
    public int RequestBytes { get; set; }
    public int ResponseBytes { get; set; }
}

public sealed class CapturedHeader
{
    public CapturedHeader() { }
    public CapturedHeader(string name, string value) { Name = name; Value = value; }
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class CapturedHttpMessage
{
    public string Method { get; set; } = "";
    public string Url { get; set; } = "";
    public string? ContentType { get; set; }
    public List<CapturedHeader> Headers { get; set; } = [];
    public string BodyBase64 { get; set; } = "";
    public string? BodyText { get; set; }
}

public sealed class CapturedHttpResponse
{
    public int Status { get; set; }
    public string? ContentType { get; set; }
    public List<CapturedHeader> Headers { get; set; } = [];
    public string BodyBase64 { get; set; } = "";
    public string? BodyText { get; set; }
}

public sealed class CapturedLysSession
{
    public string Profile { get; set; } = "";
    public string Service { get; set; } = "";
    public string Algorithm { get; set; } =
        "ECDH-P256 + SHA-256 session key; AES-256-GCM; HMAC-SHA256";
    public string ServerPublicKeyBase64 { get; set; } = "";
    public string ClientPublicKeyBase64 { get; set; } = "";
    public string SessionKeyBase64 { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Sign { get; set; } = "";
    public string RawCiphertextBase64 { get; set; } = "";
    public int RawCiphertextBytes { get; set; }
}

public sealed class CapturedLysResponse
{
    public string? Field { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }
    public string? CiphertextBase64 { get; set; }
    public bool? SignaturePresent { get; set; }
    public bool? SignatureValid { get; set; }
    public string? Signature { get; set; }
    public bool Decrypted { get; set; }
    public string? Plaintext { get; set; }
    public string? Error { get; set; }
}

public sealed class CapturedExchange
{
    public CapturedHttpMessage Request { get; set; } = new();
    public string? RequestPlaintext { get; set; }
    public CapturedHttpResponse? Response { get; set; }
    public CapturedLysResponse? LysResponse { get; set; }
}

/// <summary>An HTTP request as seen at the capture listener, before the proxy rewrites it.</summary>
public sealed class CaptureInboundRequest
{
    public string Method { get; set; } = "";
    public string Url { get; set; } = "";
    public string PathAndQuery { get; set; } = "/";
    public List<CapturedHeader> Headers { get; set; } = [];
    public byte[] Body { get; set; } = [];
}

/// <summary>The HTTP status and body written back to the capture listener's caller.</summary>
public sealed class CaptureProxyResult
{
    public string CaptureId { get; set; } = "";
    public int StatusCode { get; set; }
    public string ContentType { get; set; } = "application/json; charset=utf-8";
    public byte[] Body { get; set; } = [];
    public bool FromUpstreamWire { get; set; }
    public List<CapturedHeader> UpstreamHeaders { get; set; } = [];
}

public sealed record CaptureRoutesResponse(IReadOnlyList<CaptureRouteInfo> Routes);
public sealed record CaptureRecordsResponse(IReadOnlyList<CaptureSummary> Records);
public sealed record CaptureClearResponse(bool Cleared);
