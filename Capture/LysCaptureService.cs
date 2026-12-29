#nullable enable

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SilverPalace.Http;

namespace SilverPalace.Capture;

/// <summary>
/// Active Lys HTTP capture gateway. An outgoing request gets its own ephemeral
/// NIST P-256 key pair, a fresh ECDH-derived AES key and fresh HMAC metadata, so
/// both sides of the re-originated exchange can be kept in plaintext.
/// </summary>
public sealed class LysCaptureService
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly JsonSerializerOptions ErrorJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly HashSet<string> SkippedRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE",
        "Trailer", "Transfer-Encoding", "Upgrade", "Content-Length", "Expect", "HTTP2-Settings",
        "Accept-Encoding", "X-Palace-Dev",
    };
    private static readonly HashSet<string> ContentHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Location",
        "Content-MD5", "Content-Range", "Content-Type", "Expires", "Last-Modified",
    };

    private readonly HttpClient _http;
    private readonly CaptureStore _store;
    private readonly CaptureOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<LysCaptureService> _logger;
    private readonly Dictionary<string, Route> _routes = new(StringComparer.OrdinalIgnoreCase);

    public LysCaptureService(
        HttpClient http,
        CaptureOptions options,
        CaptureStore store,
        TimeProvider time,
        ILogger<LysCaptureService> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        options.Validate();
        foreach (var pair in options.Routes)
        {
            string name = pair.Key;
            CaptureRouteOptions route = pair.Value;
            if (!_routes.TryAdd(name, new Route(name, route, new Uri(route.BaseUrl, UriKind.Absolute), ResolveServerKey(route))))
                throw new ArgumentException($"Duplicate capture route '{name}' (route names are case-insensitive).");
        }
    }

    public IReadOnlyList<CaptureRouteInfo> GetRoutes() =>
        _routes.Values
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => new CaptureRouteInfo(
                r.Name,
                r.BaseUri.GetLeftPart(UriPartial.Path).TrimEnd('/'),
                r.Options.ProfileName,
                r.Options.EffectiveService,
                r.Options.UsesLys))
            .ToList();

    public bool HasRoute(string name) => _routes.ContainsKey(name);
    public int MaxRequestBytes => _options.MaxRequestBytes;

    public async Task<CaptureProxyResult> ProxyAsync(
        string routeName,
        CaptureInboundRequest inbound,
        bool rawOnly,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(inbound);
        if (!_routes.TryGetValue(routeName, out Route? route))
            return Error(404, "unknown_capture_route", $"Unknown capture route '{routeName}'.", null);

        DateTimeOffset started = _time.GetUtcNow();
        string id = CaptureStore.NewId(started);
        var record = new CaptureRecord
        {
            Id = id,
            Route = route.Name,
            Mode = rawOnly ? "raw-passthrough" : route.Options.UsesLys ? "lys-reoriginate" : "http-passthrough",
            StartedAt = started,
            Incoming = DescribeIncoming(inbound),
        };

        CaptureProxyResult result;
        try
        {
            result = rawOnly || !route.Options.UsesLys
                ? await ForwardOpaqueAsync(record, route, inbound, rawOnly, token)
                : await ForwardLysAsync(record, route, inbound, token);
        }
        catch (ProxyFailure failure)
        {
            record.Outcome = failure.Outcome;
            record.Error = failure.Message;
            result = Error(failure.Status, failure.Code, failure.Message, id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            record.Outcome = "cancelled";
            record.Error = "The caller cancelled the request.";
            result = Error(499, "capture_cancelled", record.Error, id);
        }
        catch (OperationCanceledException)
        {
            record.Outcome = "upstream-timeout";
            record.Error = $"No upstream response arrived within {_options.TimeoutSeconds} seconds.";
            result = Error(504, "capture_upstream_timeout", record.Error, id);
        }
        catch (HttpRequestException error)
        {
            record.Outcome = "upstream-error";
            record.Error = error.Message;
            result = Error(502, "capture_upstream_unreachable", error.Message, id);
        }
        catch (IOException error)
        {
            record.Outcome = "upstream-error";
            record.Error = error.Message;
            result = Error(502, "capture_upstream_io_error", error.Message, id);
        }
        catch (Exception error)
        {
            record.Outcome = "internal-error";
            record.Error = error.Message;
            _logger.LogError(error, "Capture {CaptureId} failed", id);
            result = Error(502, "capture_internal_error", error.Message, id);
        }
        finally
        {
            DateTimeOffset completed = _time.GetUtcNow();
            record.CompletedAt = completed;
            record.DurationMs = Math.Max(0, (long)(completed - started).TotalMilliseconds);
            try
            {
                await _store.AppendAsync(record, CancellationToken.None);
            }
            catch (Exception error)
            {
                _logger.LogError(error, "Could not persist capture {CaptureId}", id);
            }
        }

        result.CaptureId = id;
        return result;
    }

    private async Task<CaptureProxyResult> ForwardLysAsync(
        CaptureRecord record, Route route, CaptureInboundRequest inbound, CancellationToken token)
    {
        if (!inbound.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            throw new ProxyFailure(405, "capture_method_not_allowed", "rejected",
                "Lys capture routes accept POST only. Use /capture/raw/{route}/{path} for other methods.");

        bool hasLysHeaders =
            HeaderValue(inbound.Headers, LysCryptoConstants.HeaderClientPub) is not null ||
            string.Equals(HeaderValue(inbound.Headers, LysCryptoConstants.HeaderRequestBase64Encoded),
                "true", StringComparison.OrdinalIgnoreCase);
        bool forcePlaintext = string.Equals(HeaderValue(inbound.Headers, "X-Palace-Capture-Plaintext"),
            "1", StringComparison.Ordinal);
        if (hasLysHeaders && !forcePlaintext && !LooksLikeJson(inbound.Body))
        {
            throw new ProxyFailure(415, "capture_plaintext_required", "rejected",
                "The incoming body still looks like a caller-sealed Lys payload. This proxy cannot derive that " +
                "caller's ephemeral private key. Send plaintext JSON to re-originate a fresh session, or use " +
                "/capture/raw/{route}/{path} to relay the original ciphertext unchanged.");
        }

        using LysCryptoSession session = new(route.ServerPublicKeyBase64!, route.Options.EffectiveService,
            route.Options.EffectiveSignKey());
        LysEncryptedRequest encrypted = session.EncryptRequest(inbound.Body);
        Uri uri = BuildTargetUri(route, inbound.PathAndQuery);

        record.Session = new CapturedLysSession
        {
            Profile = route.Options.ProfileName ?? "Custom",
            Service = session.Service,
            ServerPublicKeyBase64 = route.ServerPublicKeyBase64!,
            ClientPublicKeyBase64 = session.ClientPublicKeyBase64,
            SessionKeyBase64 = Convert.ToBase64String(session.ExportSessionKey()),
            Timestamp = encrypted.Timestamp,
            Nonce = encrypted.Nonce,
            Sign = encrypted.Sign,
            RawCiphertextBase64 = encrypted.BodyBase64,
            RawCiphertextBytes = encrypted.RawCiphertext.Length,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        CopyRequestHeaders(inbound.Headers, request, sealLys: true);
        encrypted.ApplyTo(request);
        byte[] wireBody = Encoding.UTF8.GetBytes(encrypted.BodyBase64);
        record.Upstream = new CapturedExchange
        {
            Request = DescribeRequest(request, uri, wireBody, encrypted.BodyBase64),
            RequestPlaintext = TryUtf8(inbound.Body),
        };

        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        record.HttpStatus = (int)response.StatusCode;
        byte[] responseBody = await ReadBoundedAsync(response, token);
        CapturedHttpResponse responseInfo = DescribeResponse(response, responseBody);
        record.Upstream.Response = responseInfo;

        CapturedLysResponse analyzed = AnalyzeLysResponse(record, responseInfo, responseBody, session);
        if (analyzed.Decrypted)
        {
            record.Outcome = "completed";
            return new CaptureProxyResult
            {
                StatusCode = (int)response.StatusCode,
                Body = Encoding.UTF8.GetBytes(analyzed.Plaintext ?? ""),
                ContentType = "application/json; charset=utf-8",
            };
        }

        if (record.Outcome is "response-signature-invalid" or "response-decrypt-failed")
        {
            string code = record.Outcome == "response-signature-invalid"
                ? "capture_response_signature_invalid"
                : "capture_response_decrypt_failed";
            string message = analyzed.Error ?? record.Outcome;
            return Error(502, code, message, record.Id);
        }
        if (record.Outcome == "response-not-json")
            throw new ProxyFailure(502, "capture_response_not_json", "response-not-json",
                analyzed.Error ?? "The upstream response is not a JSON object.");
        record.Outcome = "completed";
        return new CaptureProxyResult
        {
            StatusCode = (int)response.StatusCode,
            Body = responseBody,
            ContentType = responseInfo.ContentType ?? "application/json",
        };
    }

    private CapturedLysResponse AnalyzeLysResponse(
        CaptureRecord record, CapturedHttpResponse responseInfo, byte[] body, LysCryptoSession session)
    {
        List<string> signs = responseInfo.Headers
            .Where(h => h.Name.Equals(LysCryptoConstants.HeaderSign, StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Value.Trim()).ToList();
        string? sign = signs.LastOrDefault(v => v.Length > 0);
        var lys = new CapturedLysResponse
        {
            SignaturePresent = sign is not null,
            Signature = signs.Count > 0 ? string.Join(", ", signs) : null,
        };
        record.Upstream!.LysResponse = lys;

        string outerText;
        try
        {
            outerText = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            lys.Error = "The upstream response body is not UTF-8 JSON.";
            record.Outcome = "response-not-json";
            return lys;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(outerText);
        }
        catch (JsonException error)
        {
            lys.Error = "The upstream response body is not JSON: " + error.Message;
            record.Outcome = "response-not-json";
            return lys;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                lys.Error = "The upstream response JSON root is not an object.";
                record.Outcome = "response-not-json";
                return lys;
            }

            if (root.TryGetProperty("code", out JsonElement code))
                lys.Code = code.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    ? null : code.ValueKind == JsonValueKind.String ? code.GetString() : code.GetRawText();
            if (root.TryGetProperty("message", out JsonElement message))
                lys.Message = message.ValueKind == JsonValueKind.String ? message.GetString()
                    : message.ValueKind == JsonValueKind.Null ? null : message.GetRawText();

            if (lys.Code is not null && lys.Code != "0")
            {
                lys.Error = $"Server returned non-zero response code: {lys.Code}.";
                return lys;
            }

            string? field = "ret";
            if (!TryGetNonEmptyString(root, "ret", out string? payload))
            {
                field = "data";
                TryGetNonEmptyString(root, "data", out payload);
            }
            if (string.IsNullOrEmpty(payload))
            {
                lys.Error = "Response JSON contains neither a non-empty 'ret' nor 'data' string.";
                return lys;
            }

            lys.Field = field;
            lys.CiphertextBase64 = payload;
            if (sign is not null)
            {
                bool valid = record.Session is not null &&
                             session.Verify(record.Session.Timestamp, record.Session.Nonce,
                                 Encoding.UTF8.GetBytes(payload), sign);
                lys.SignatureValid = valid;
                if (!valid)
                {
                    lys.Error = "Response Lys-Sign verification failed.";
                    record.Outcome = "response-signature-invalid";
                    return lys;
                }
            }

            try
            {
                byte[] raw = Convert.FromBase64String(payload);
                if (raw.Length < LysCryptoConstants.NonceSizeBytes + LysCryptoConstants.TagSizeBytes)
                    throw new CryptographicException($"Encrypted payload is too short ({raw.Length} bytes).");
                byte[] key = Convert.FromBase64String(record.Session!.SessionKeyBase64);
                byte[] plaintext = LysCryptoSession.DecryptAesGcm(key, raw);
                CryptographicOperations.ZeroMemory(key);
                try
                {
                    lys.Plaintext = StrictUtf8.GetString(plaintext);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
                lys.Decrypted = true;
            }
            catch (Exception error) when (error is FormatException or CryptographicException or DecoderFallbackException)
            {
                lys.Error = "Response payload decryption failed: " + error.Message;
                record.Outcome = "response-decrypt-failed";
            }
            return lys;
        }
    }

    private async Task<CaptureProxyResult> ForwardOpaqueAsync(
        CaptureRecord record, Route route, CaptureInboundRequest inbound, bool rawOnly, CancellationToken token)
    {
        Uri uri = BuildTargetUri(route, inbound.PathAndQuery);
        bool hasBody = inbound.Body.Length > 0 ||
                       inbound.Method is "POST" or "PUT" or "PATCH";
        using var request = new HttpRequestMessage(new HttpMethod(inbound.Method), uri)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        if (hasBody) request.Content = new ByteArrayContent(inbound.Body);
        CopyRequestHeaders(inbound.Headers, request, sealLys: false);
        record.Upstream = new CapturedExchange
        {
            Request = DescribeRequest(request, uri, inbound.Body),
            RequestPlaintext = rawOnly ? null : TryUtf8(inbound.Body),
        };

        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        record.HttpStatus = (int)response.StatusCode;
        byte[] body = await ReadBoundedAsync(response, token);
        CapturedHttpResponse responseInfo = DescribeResponse(response, body);
        record.Upstream.Response = responseInfo;
        record.Outcome = "completed";
        return new CaptureProxyResult
        {
            CaptureId = record.Id,
            StatusCode = (int)response.StatusCode,
            ContentType = responseInfo.ContentType ?? "application/octet-stream",
            Body = body,
            FromUpstreamWire = true,
            UpstreamHeaders = responseInfo.Headers,
        };
    }

    private async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content is null) return [];
        await using Stream stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        byte[] buffer = new byte[81920];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, token);
            if (read == 0) break;
            if (output.Length + read > _options.MaxResponseBytes)
                throw new ProxyFailure(502, "capture_response_too_large", "response-too-large",
                    $"The upstream response exceeds Capture:MaxResponseBytes ({_options.MaxResponseBytes}).");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private Uri BuildTargetUri(Route route, string pathAndQuery)
    {
        if (string.IsNullOrEmpty(pathAndQuery)) pathAndQuery = "/";
        int separator = pathAndQuery.IndexOf('?');
        string path = separator >= 0 ? pathAndQuery[..separator] : pathAndQuery;
        string query = separator >= 0 ? pathAndQuery[(separator + 1)..] : "";
        if (!path.StartsWith('/')) path = "/" + path;
        if (path.Contains('\\') || path.Any(char.IsControl) || query.Any(char.IsControl))
            throw new ProxyFailure(400, "capture_bad_route", "rejected", "The upstream path contains invalid characters.");

        string[] segments = path.Split('/');
        foreach (string segment in segments)
        {
            if (segment is "." or "..")
                throw new ProxyFailure(400, "capture_bad_route", "rejected", "The upstream path must not contain dot segments.");
        }

        string baseText = route.BaseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        string combined = baseText + "/" + path.TrimStart('/') + (separator >= 0 ? "?" + query : "");
        if (!Uri.TryCreate(combined, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != route.BaseUri.Scheme ||
            !uri.Host.Equals(route.BaseUri.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != route.BaseUri.Port)
            throw new ProxyFailure(400, "capture_bad_route", "rejected",
                "The upstream path resolves outside the configured capture route.");
        return uri;
    }

    private static void CopyRequestHeaders(IEnumerable<CapturedHeader> headers, HttpRequestMessage request, bool sealLys)
    {
        foreach (CapturedHeader header in headers)
        {
            string name = header.Name;
            if (name.Length == 0 || SkippedRequestHeaders.Contains(name) ||
                name.StartsWith("x-palace-capture-", StringComparison.OrdinalIgnoreCase))
                continue;
            if (sealLys && (name.Equals(LysCryptoConstants.HeaderClientPub, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(LysCryptoConstants.HeaderSign, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(LysCryptoConstants.HeaderTimestamp, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(LysCryptoConstants.HeaderNonce, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(LysCryptoConstants.HeaderService, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals(LysCryptoConstants.HeaderRequestBase64Encoded, StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                continue;

            if (ContentHeaders.Contains(name) || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            {
                request.Content ??= new ByteArrayContent([]);
                request.Content.Headers.TryAddWithoutValidation(name, header.Value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, header.Value);
            }
        }
    }

    private static CapturedHttpMessage DescribeRequest(
        HttpRequestMessage request, Uri uri, byte[] body, string? bodyText = null)
    {
        var headers = new List<CapturedHeader>();
        AddHeaders(headers, request.Headers);
        headers.Add(new CapturedHeader("Host", request.Headers.Host ?? uri.Authority));
        if (request.Content is not null) AddHeaders(headers, request.Content.Headers);
        return new CapturedHttpMessage
        {
            Method = request.Method.Method,
            Url = uri.AbsoluteUri,
            ContentType = request.Content?.Headers.ContentType?.ToString(),
            Headers = headers,
            BodyBase64 = Convert.ToBase64String(body),
            BodyText = bodyText ?? TryUtf8(body),
        };
    }

    private static CapturedHttpMessage DescribeIncoming(CaptureInboundRequest inbound) => new()
    {
        Method = inbound.Method,
        Url = inbound.Url,
        ContentType = HeaderValue(inbound.Headers, "Content-Type"),
        Headers = inbound.Headers.Select(h => new CapturedHeader(h.Name, h.Value)).ToList(),
        BodyBase64 = Convert.ToBase64String(inbound.Body),
        BodyText = TryUtf8(inbound.Body),
    };

    private CapturedHttpResponse DescribeResponse(HttpResponseMessage response, byte[] body)
    {
        var headers = new List<CapturedHeader>();
        AddHeaders(headers, response.Headers);
        if (response.Content is not null) AddHeaders(headers, response.Content.Headers);
        return new CapturedHttpResponse
        {
            Status = (int)response.StatusCode,
            ContentType = response.Content?.Headers.ContentType?.ToString(),
            Headers = headers,
            BodyBase64 = Convert.ToBase64String(body),
            BodyText = TryUtf8(body),
        };
    }

    private static void AddHeaders(List<CapturedHeader> target, System.Net.Http.Headers.HttpHeaders headers)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in headers)
            foreach (string value in header.Value)
                target.Add(new CapturedHeader(header.Key, value));
    }

    private static string? TryUtf8(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    private static string? HeaderValue(IEnumerable<CapturedHeader> headers, string name) =>
        headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool TryGetNonEmptyString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (root.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            string? text = element.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                value = text;
                return true;
            }
        }
        return false;
    }

    private static bool LooksLikeJson(byte[] body)
    {
        ReadOnlySpan<byte> span = body;
        if (span.StartsWith(Utf8Bom)) span = span[3..];
        int index = 0;
        while (index < span.Length && span[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            index++;
        return index < span.Length && span[index] is (byte)'{' or (byte)'[';
    }

    private static string? ResolveServerKey(CaptureRouteOptions route)
    {
        if (!string.IsNullOrWhiteSpace(route.ServerPublicKeyBase64))
            return route.ServerPublicKeyBase64.Trim();
        return route.Profile switch
        {
            LysCryptoProfile.LaunchServer => LysCryptoConstants.DecryptEmbeddedLaunchServerPublicKeyBase64(),
            LysCryptoProfile.AccountServer => LysCryptoConstants.DecryptEmbeddedAccountServerPublicKeyBase64(),
            LysCryptoProfile.PaymentServer => LysCryptoConstants.DecryptEmbeddedAccountServerPublicKeyBase64(),
            LysCryptoProfile.ClientSupport => LysCryptoConstants.ClientSupportServerPubKeyBase64,
            _ => null,
        };
    }

    private static CaptureProxyResult Error(
        int status, string code, string? message, string? captureId)
    {
        byte[] body = SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(
            new SilverPalace.Http.Models.ApiErrorResponse(code, message, captureId),
            SilverPalace.Serialization.AotJson.Camel);
        return new CaptureProxyResult
        {
            CaptureId = captureId ?? "",
            StatusCode = status,
            ContentType = "application/json; charset=utf-8",
            Body = body,
        };
    }

    private sealed record Route(
        string Name, CaptureRouteOptions Options, Uri BaseUri, string? ServerPublicKeyBase64);

    private sealed class ProxyFailure(int status, string code, string outcome, string message) : Exception(message)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
        public string Outcome { get; } = outcome;
    }
}

public sealed record CaptureRouteInfo(
    string Name, string BaseUrl, string? Profile, string Service, bool Encrypts);
