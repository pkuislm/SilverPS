using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SilverPalace.Capture;
using SilverPalace.Http;

internal static class CaptureChecks
{
    public static async Task Run()
    {
        await CheckReferenceVectors();
        DirectoryInfo directory = Directory.CreateTempSubdirectory("palace-capture-");
        try
        {
            using ECDiffieHellman serverKeys = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            using var serverCrypto = new LysCryptoServer(serverKeys, "capture-test");
            var upstream = new FakeLysUpstream(serverCrypto);
            var options = new CaptureOptions
            {
                DataDirectory = directory.FullName,
                Routes =
                {
                    ["test"] = new CaptureRouteOptions
                    {
                        BaseUrl = "https://capture.invalid/base",
                        Service = "capture-test",
                        ServerPublicKeyBase64 = Convert.ToBase64String(serverKeys.ExportSubjectPublicKeyInfo()),
                    },
                    ["plain"] = new CaptureRouteOptions { BaseUrl = "https://plain.invalid/prefix/" },
                },
            };
            var store = new CaptureStore(options);
            using var client = new HttpClient(upstream) { Timeout = TimeSpan.FromSeconds(10) };
            var service = new LysCaptureService(client, options, store, TimeProvider.System,
                NullLogger<LysCaptureService>.Instance);

            const string requestPlaintext = "{\"name\":\"银宫\",\"n\":7}";
            CaptureInboundRequest Request(string pathAndQuery = "/api/v2/echo?x=1", string? body = null,
                params CapturedHeader[] additions)
            {
                var headers = new List<CapturedHeader>
                {
                    new("Content-Type", "application/json"),
                    new("X-Palace-Dev", "1"),
                    new("lys-client-pub", "stale-client-key"),
                    new("lys-request-base64encoded", "true"),
                    new("Lys-Traceid", "trace-abc"),
                    new("Authorization", "Bearer hidden"),
                    new("Content-Length", "1"),
                };
                headers.AddRange(additions);
                return new CaptureInboundRequest
                {
                    Method = "POST",
                    Url = "http://127.0.0.1:5186/capture/test" + pathAndQuery,
                    PathAndQuery = pathAndQuery,
                    Headers = headers,
                    Body = Encoding.UTF8.GetBytes(body ?? requestPlaintext),
                };
            }

            // Re-originate a signed session and return the decrypted body.
            upstream.ResponsePlaintext = "{\"ok\":true,\"items\":[1,2,3]}";
            upstream.ResponseMode = FakeLysUpstream.Mode.SignedData;
            CaptureProxyResult result = await service.ProxyAsync("test", Request(), rawOnly: false);
            if (result.StatusCode != 200 || Encoding.UTF8.GetString(result.Body) != upstream.ResponsePlaintext)
            {
                CaptureRecord? failed = await store.GetAsync(result.CaptureId);
                throw new Exception("Capture check failed: decrypted response was not returned. Result " +
                    result.StatusCode + " " + Encoding.UTF8.GetString(result.Body) + "; record " +
                    (failed?.Outcome ?? "missing") + " " + (failed?.Error ?? failed?.Upstream?.LysResponse?.Error));
            }
            Assert(!result.FromUpstreamWire && result.CaptureId.Length > 0, "capture metadata missing");
            Assert(upstream.RequestUri == "https://capture.invalid/base/api/v2/echo?x=1", "upstream URL mismatch");
            Assert(upstream.LastPlaintext == requestPlaintext, "upstream did not receive the plaintext request");
            Assert(upstream.LastHeaders.Any(h => h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                                                 && h.Value == "Bearer hidden"), "end-to-end header not forwarded");
            Assert(upstream.LastHeaders.Any(h => h.Name.Equals("Lys-Traceid", StringComparison.OrdinalIgnoreCase)),
                "non-crypto Lys header not forwarded");
            Assert(!upstream.LastHeaders.Any(h => h.Name.Equals("X-Palace-Dev", StringComparison.OrdinalIgnoreCase)),
                "local dev header leaked upstream");
            Assert(upstream.LastHeaders.Where(h => h.Name.Equals("Lys-Client-Pub", StringComparison.OrdinalIgnoreCase))
                       .Select(h => h.Value).Single() != "stale-client-key",
                "stale client key was forwarded");

            CaptureRecord? record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "completed", Mode: "lys-reoriginate" }, "capture record outcome");
            Assert(record!.Incoming.BodyText == requestPlaintext, "incoming plaintext missing");
            Assert(record.Upstream!.RequestPlaintext == requestPlaintext, "upstream plaintext missing");
            Assert(record.Upstream.Request.BodyText == record.Session!.RawCiphertextBase64,
                "upstream wire body missing");
            Assert(Convert.FromBase64String(record.Session.RawCiphertextBase64).Length ==
                   record.Session.RawCiphertextBytes, "raw ciphertext length");
            Assert(record.Session.Sign ==
                   LysCryptoSession.ComputeSign(Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii),
                       "capture-test", record.Session.Timestamp, record.Session.Nonce,
                       Convert.FromBase64String(record.Session.RawCiphertextBase64)),
                "recorded request signature is wrong");
            Assert(upstream.LastSessionKey is not null &&
                   record.Session.SessionKeyBase64 == Convert.ToBase64String(upstream.LastSessionKey),
                "recorded session key differs from upstream-derived key");
            Assert(record.Upstream.LysResponse is { Decrypted: true, SignaturePresent: true, SignatureValid: true,
                       Field: "data", Plaintext: var decrypted } && decrypted == upstream.ResponsePlaintext,
                "decrypted response not recorded");
            Assert(record.Upstream.Response!.BodyText!.Contains("\"data\":"), "outer response not recorded");
            Assert(record.Upstream.Request.Headers.Any(h => h.Name == "Content-Type" &&
                                                           h.Value.StartsWith("application/json")),
                "Lys content type not recorded");

            // `ret` is also supported, and an absent response signature is accepted like the launcher does.
            upstream.ResponseMode = FakeLysUpstream.Mode.UnsignedRet;
            upstream.ResponsePlaintext = "{\"token\":\"ret-field\"}";
            result = await service.ProxyAsync("test", Request(), rawOnly: false);
            Assert(result.StatusCode == 200 && Encoding.UTF8.GetString(result.Body) == upstream.ResponsePlaintext,
                "unsigned ret response was not decrypted");
            record = await store.GetAsync(result.CaptureId);
            Assert(record!.Upstream!.LysResponse is { Field: "ret", Decrypted: true,
                       SignaturePresent: false, SignatureValid: null }, "unsigned response analysis");

            // Force treating a non-object plaintext as plain input.
            upstream.ResponseMode = FakeLysUpstream.Mode.SignedData;
            upstream.ResponsePlaintext = "{\"ok\":true}";
            result = await service.ProxyAsync("test",
                Request(body: "not-json-but-forced", additions: new CapturedHeader("X-Palace-Capture-Plaintext", "1")),
                rawOnly: false);
            Assert(result.StatusCode == 200 && upstream.LastPlaintext == "not-json-but-forced",
                "forced plaintext was not sealed");

            // A response signature over a different payload is rejected.
            upstream.ResponseMode = FakeLysUpstream.Mode.BadSignature;
            result = await service.ProxyAsync("test", Request(), rawOnly: false);
            Assert(result.StatusCode == 502 && ErrorCode(result) == "capture_response_signature_invalid",
                "bad response signature accepted");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "response-signature-invalid" } &&
                   record.Upstream!.LysResponse is { SignaturePresent: true, SignatureValid: false, Decrypted: false },
                "bad signature record");

            // A signed payload with a damaged GCM tag fails decryption and is reported as such.
            upstream.ResponseMode = FakeLysUpstream.Mode.DamagedCiphertext;
            result = await service.ProxyAsync("test", Request(), rawOnly: false);
            Assert(result.StatusCode == 502 && ErrorCode(result) == "capture_response_decrypt_failed",
                "damaged ciphertext accepted");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "response-decrypt-failed" } &&
                   record.Upstream!.LysResponse is { SignatureValid: true, Decrypted: false },
                "decrypt failure record");

            // Non-zero business code is preserved as the outer JSON response.
            upstream.ResponseMode = FakeLysUpstream.Mode.BusinessError;
            result = await service.ProxyAsync("test", Request(), rawOnly: false);
            Assert(result.StatusCode == 200 && Encoding.UTF8.GetString(result.Body).Contains("1001"),
                "business error envelope was not returned");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "completed" } &&
                   record.Upstream!.LysResponse is { Code: "1001", Message: "denied", Decrypted: false },
                "business error record");

            // Non-JSON upstream response is recorded and reported without pretending to decrypt it.
            upstream.ResponseMode = FakeLysUpstream.Mode.PlainHttpError;
            result = await service.ProxyAsync("test", Request(), rawOnly: false);
            Assert(result.StatusCode == 502 && ErrorCode(result) == "capture_response_not_json",
                "non-JSON upstream response not reported");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "response-not-json", HttpStatus: 502 } &&
                   record.Upstream!.Response!.BodyText == "upstream exploded",
                "non-JSON response record");

            // An already-sealed caller body cannot be opened by the proxy. It is rejected with a hint.
            int calls = upstream.Calls;
            const string opaque = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
            result = await service.ProxyAsync("test",
                Request(body: opaque, additions: new CapturedHeader("lys-client-pub", "caller-pub")), rawOnly: false);
            Assert(result.StatusCode == 415 && ErrorCode(result) == "capture_plaintext_required" &&
                   upstream.Calls == calls, "caller-sealed body was not rejected before upstream");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Outcome: "rejected", Session: null } && record.Upstream is null &&
                   record.Error!.Contains("private key"), "rejected body was not recorded");

            // Raw relay keeps the original body and crypto headers untouched, including binary.
            upstream.ResponseMode = FakeLysUpstream.Mode.SignedData;
            upstream.ResponsePlaintext = "{\"unused\":true}";
            byte[] rawBody = [0, 1, 2, 250, 251, 252, 253, 254, 255];
            result = await service.ProxyAsync("test", Request(body: Convert.ToBase64String(rawBody)), rawOnly: true);
            Assert(result.StatusCode == 200 && result.FromUpstreamWire, "raw relay did not return upstream wire");
            Assert(upstream.LastRawBody!.SequenceEqual(Encoding.UTF8.GetBytes(Convert.ToBase64String(rawBody))),
                "raw relay changed the body");
            Assert(upstream.LastHeaders.Any(h => h.Name.Equals("lys-client-pub", StringComparison.OrdinalIgnoreCase)
                                                 && h.Value == "stale-client-key"), "raw relay changed Lys headers");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Mode: "raw-passthrough", Session: null, Outcome: "completed" } &&
                   record.Upstream!.LysResponse is null, "raw relay record");

            // Non-Lys route forwards both directions unchanged, including content type and status.
            var plainHandler = new PlainUpstream();
            using var plainClient = new HttpClient(plainHandler) { Timeout = TimeSpan.FromSeconds(10) };
            var plainService = new LysCaptureService(plainClient, options, store, TimeProvider.System,
                NullLogger<LysCaptureService>.Instance);
            result = await plainService.ProxyAsync("plain",
                new CaptureInboundRequest
                {
                    Method = "POST",
                    Url = "http://127.0.0.1:5186/capture/plain/api/items",
                    PathAndQuery = "/api/items",
                    Headers =
                    [
                        new CapturedHeader("Content-Type", "text/plain; charset=utf-8"),
                        new CapturedHeader("X-Palace-Dev", "1"),
                        new CapturedHeader("X-Custom", "value"),
                    ],
                    Body = "plain body"u8.ToArray(),
                }, rawOnly: false);
            Assert(result.StatusCode == 201 && Encoding.UTF8.GetString(result.Body) == "plain reply" &&
                   result.FromUpstreamWire, "plain proxy response changed");
            Assert(plainHandler.Url == "https://plain.invalid/prefix/api/items" &&
                   plainHandler.Body == "plain body" &&
                   plainHandler.Headers.Any(h => h.Name == "X-Custom" && h.Value == "value") &&
                   plainHandler.Headers.All(h => h.Name != "X-Palace-Dev"),
                "plain proxy request changed");
            record = await store.GetAsync(result.CaptureId);
            Assert(record is { Mode: "http-passthrough", Outcome: "completed" } &&
                   record.Upstream!.Request.Url == "https://plain.invalid/prefix/api/items" &&
                   record.Upstream.Response is { Status: 201, BodyText: "plain reply" },
                "plain proxy record");

            // Listing is newest-first and supports route filtering; records survive a new store instance.
            var listed = await store.ListAsync(limit: 200);
            Assert(listed.Count == 10 && listed[0].Id == result.CaptureId &&
                   listed.Any(s => s.Lys && s.Decrypted) && listed.All(s => s.Outcome != "completed" || s.HttpStatus is not null),
                "capture listing");
            Assert((await store.ListAsync(route: "plain")).All(s => s.Route == "plain") &&
                   (await store.ListAsync(route: "plain")).Count == 1, "route filter");
            var reopened = new CaptureStore(options);
            Assert(await reopened.GetAsync(result.CaptureId) is { Upstream.Response.BodyText: "plain reply" },
                "capture record did not survive reopen");
            Assert(await reopened.GetAsync("../index") is null, "invalid capture id accepted");
            await reopened.ClearAsync();
            Assert((await reopened.ListAsync()).Count == 0 && (await reopened.GetAsync(result.CaptureId)) is null,
                "capture clear failed");

            // Retention removes the oldest record files and index entries.
            var limited = new CaptureOptions
            {
                DataDirectory = directory.FullName,
                MaxRecords = 2,
                Routes = { ["test"] = new CaptureRouteOptions { BaseUrl = "https://capture.invalid" } },
            };
            var retained = new CaptureStore(limited);
            string firstId = "";
            for (int i = 0; i < 3; i++)
            {
                var item = new CaptureRecord
                {
                    Id = CaptureStore.NewId(DateTimeOffset.UtcNow.AddMilliseconds(i)),
                    Route = "test",
                    Mode = "test",
                    Outcome = "completed",
                    HttpStatus = 200,
                    StartedAt = DateTimeOffset.UtcNow,
                    CompletedAt = DateTimeOffset.UtcNow,
                };
                if (i == 0) firstId = item.Id;
                await retained.AppendAsync(item);
                await Task.Delay(2);
            }
            var remaining = await retained.ListAsync();
            Assert(remaining.Count == 2 && remaining.All(s => s.Id != firstId) &&
                   await retained.GetAsync(firstId) is null, "MaxRecords retention");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CheckReferenceVectors()
    {
        byte[] serverSpki = Convert.FromBase64String(LysCryptoConstants.DecryptEmbeddedLaunchServerPublicKeyBase64());
        Assert(serverSpki.Length == 91 && serverSpki.AsSpan(0, 26).SequenceEqual(LysCryptoConstants.P256SpkiPrefix) &&
               serverSpki[26] == 0x04, "embedded launch-server key did not decrypt to P-256 SPKI");

        // Official1.chlsj flow 2 (/api/v2/launch/getGameDataV7): request carries a valid launcher signature.
        const string referenceBody =
            "UhC1gEMSmtqmMQPjv0+YoHXKe3gq32qU0PUiozdEulPMr/weK3alyBLa7cIivAw/dQ90aTaJRiSM7hW8wTkzZpdONw3kiPD2Q02/NLeqgqwp7s8eOC2X3CQ69QEn1uilvuM4WipuefgDq6p8s2SToYzEzPKw6cJ4LMeAtaxZVAKIl6BGAd+sdZJbpJeai44DDp8z9I9HZuaWTPffpBxN91EFhlR54KXKGtAL5M+QPExlTRg3NxI9Xxgx/lVBFOb6VphnlRHUF3W4FuNHGOzgQlCnStdwxKJKdMDS0fNNKzC/rBtR";
        string sign = LysCryptoSession.ComputeSign(
            Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii),
            "launch-server", "1797871611", "706a790f-a96c-4c4c-b152-1e707594fd6f",
            Convert.FromBase64String(referenceBody));
        Assert(sign == "7dc58b0cbb919c31bcb92db172449dc8502a1ea61483a065445ece79ee74656a",
            "request signing does not match Official1.chlsj");
        byte[] accountSpki = Convert.FromBase64String(LysCryptoConstants.DecryptEmbeddedAccountServerPublicKeyBase64());
        Assert(accountSpki.Length == 91 && accountSpki.AsSpan(0, 26).SequenceEqual(LysCryptoConstants.P256SpkiPrefix),
            "embedded account server key did not decrypt to P-256 SPKI");

        byte[] supportSpki = Convert.FromBase64String(LysCryptoConstants.ClientSupportServerPubKeyBase64);
        Assert(supportSpki.Length == 91 && supportSpki.AsSpan(0, 26).SequenceEqual(LysCryptoConstants.P256SpkiPrefix) &&
               supportSpki[26] == 0x04, "embedded client-support key is not a valid P-256 SPKI");
        using var paymentSession = LysCryptoSession.Create(LysCryptoProfile.PaymentServer);
        using var supportSession = LysCryptoSession.Create(LysCryptoProfile.ClientSupport);
        Assert(paymentSession.Service == LysCryptoConstants.PaymentService &&
               supportSession.Service == LysCryptoConstants.ClientSupportService,
            "game-client Lys profile services mismatch");

        // Unsigned game-client requests omit Lys-Sign/Lys-Timestamp/Lys-Nonce and still decrypt server-side.
        using var serverKeys = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var server = new LysCryptoServer(serverKeys, LysCryptoConstants.ClientSupportService);
        using var unsignedClient = new LysCryptoSession(
            Convert.ToBase64String(serverKeys.ExportSubjectPublicKeyInfo()),
            LysCryptoConstants.ClientSupportService);
        var unsignedReq = unsignedClient.EncryptRequest("{\"lang\":\"zh_CN\"}", includeSignature: false);
        Assert(unsignedReq.Sign.Length == 0 && !unsignedReq.Headers.ContainsKey(LysCryptoConstants.HeaderSign) &&
               !unsignedReq.Headers.ContainsKey(LysCryptoConstants.HeaderTimestamp) &&
               !unsignedReq.Headers.ContainsKey(LysCryptoConstants.HeaderNonce),
            "unsigned Lys request still included signature headers");
        using (var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/"))
        {
            unsignedReq.ApplyTo(httpReq);
            Assert(!httpReq.Headers.Contains(LysCryptoConstants.HeaderSign) &&
                   !httpReq.Headers.Contains(LysCryptoConstants.HeaderTimestamp) &&
                   !httpReq.Headers.Contains(LysCryptoConstants.HeaderNonce),
                "ApplyTo added empty signature headers to unsigned request");
        }
        var opened = server.DecryptClientRequestBase64(unsignedReq.ClientPublicKeyBase64, unsignedReq.BodyBase64,
            "", "", null, out _);
        Assert(Encoding.UTF8.GetString(opened) == "{\"lang\":\"zh_CN\"}",
            "server could not decrypt unsigned game-client Lys request");
        await Task.CompletedTask;
    }

    private static string? ErrorCode(CaptureProxyResult result)
    {
        using JsonDocument json = JsonDocument.Parse(result.Body);
        return json.RootElement.GetProperty("error").GetString();
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception("Capture check failed: " + message);
    }

    private sealed class FakeLysUpstream(LysCryptoServer server) : HttpMessageHandler
    {
        public enum Mode
        {
            SignedData, UnsignedRet, BadSignature, DamagedCiphertext, BusinessError, PlainHttpError,
        }

        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public Mode ResponseMode { get; set; } = Mode.SignedData;
        public string ResponsePlaintext { get; set; } = "{\"ok\":true}";
        public string? RequestUri { get; private set; }
        public string? LastPlaintext { get; private set; }
        public byte[]? LastSessionKey { get; private set; }
        public byte[]? LastRawBody { get; private set; }
        public List<(string Name, string Value)> LastHeaders { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            RequestUri = request.RequestUri?.AbsoluteUri;
            LastHeaders.Clear();
            foreach (var header in request.Headers) foreach (string value in header.Value)
                LastHeaders.Add((header.Key, value));
            foreach (var header in request.Content!.Headers) foreach (string value in header.Value)
                LastHeaders.Add((header.Key, value));
            LastRawBody = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            if (request.Content.Headers.ContentType?.MediaType != "application/json")
                throw new InvalidOperationException("Lys request lost its JSON content type.");

            string clientPub = Header(request, LysCryptoConstants.HeaderClientPub);
            if (clientPub == "stale-client-key")
            {
                // Raw relay leaves the caller's original encryption untouched.
                LastPlaintext = null;
                LastSessionKey = null;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"raw\":true}", Encoding.UTF8, "application/json"),
                };
            }
            string timestamp = Header(request, LysCryptoConstants.HeaderTimestamp);
            string nonce = Header(request, LysCryptoConstants.HeaderNonce);
            string sign = Header(request, LysCryptoConstants.HeaderSign);
            if (Header(request, LysCryptoConstants.HeaderService) != "capture-test" ||
                Header(request, LysCryptoConstants.HeaderRequestBase64Encoded) != "true")
                throw new InvalidOperationException("Missing Lys service headers.");

            string bodyBase64 = Encoding.UTF8.GetString(LastRawBody);
            byte[] plaintext = server.DecryptClientRequestBase64(clientPub, bodyBase64, timestamp, nonce, sign,
                out byte[] key);
            LastPlaintext = Encoding.UTF8.GetString(plaintext);
            LastSessionKey = key;
            HttpResponseMessage response = ResponseMode switch
            {
                Mode.PlainHttpError => new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent("upstream exploded", Encoding.UTF8, "text/plain"),
                },
                Mode.BusinessError => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"code\":1001,\"message\":\"denied\",\"data\":null}",
                        Encoding.UTF8, "application/json"),
                },
                _ => MakeEncrypted(response: ResponseMode, plaintext: ResponsePlaintext, key: key,
                    timestamp: timestamp, nonce: nonce),
            };
            if (ResponseMode != Mode.PlainHttpError && ResponseMode != Mode.BusinessError)
                response.Headers.TryAddWithoutValidation("X-Trace-Id", "trace-upstream");
            return response;
        }

        private static string Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out IEnumerable<string>? values)
                ? values.Single()
                : request.Content!.Headers.TryGetValues(name, out values)
                    ? values.Single()
                    : throw new InvalidOperationException("Missing header " + name);

        private HttpResponseMessage MakeEncrypted(
            Mode response, string plaintext, byte[] key, string timestamp, string nonce)
        {
            byte[] raw = Encoding.UTF8.GetBytes(plaintext);
            (string encrypted, string signature) = server.EncryptAndSignResponse(key, raw, timestamp, nonce);
            if (response == Mode.BadSignature) signature = new string('a', 64);
            if (response == Mode.DamagedCiphertext)
            {
                byte[] damaged = Convert.FromBase64String(encrypted);
                damaged[^1] ^= 0x01;
                encrypted = Convert.ToBase64String(damaged);
                signature = LysCryptoSession.ComputeSign(
                    Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii), "capture-test",
                    timestamp, nonce, Encoding.UTF8.GetBytes(encrypted));
            }
            string field = response == Mode.UnsignedRet ? "ret" : "data";
            string outer = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["code"] = 0, ["message"] = "", [field] = encrypted,
            });
            var http = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(outer, Encoding.UTF8, "application/json"),
            };
            if (response != Mode.UnsignedRet) http.Headers.TryAddWithoutValidation("Lys-Sign", signature);
            return http;
        }
    }

    private sealed class PlainUpstream : HttpMessageHandler
    {
        public string? Url { get; private set; }
        public string? Body { get; private set; }
        public List<(string Name, string Value)> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.AbsoluteUri;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            foreach (var header in request.Headers) foreach (string value in header.Value)
                Headers.Add((header.Key, value));
            foreach (var header in request.Content!.Headers) foreach (string value in header.Value)
                Headers.Add((header.Key, value));
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("plain reply", Encoding.UTF8, "text/plain"),
            };
        }
    }
}
