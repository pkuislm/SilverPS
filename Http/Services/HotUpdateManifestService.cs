using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilverPalace.Http.Models;
using SilverPalace.Resource;

namespace SilverPalace.Http.Services;

public sealed record HotUpdateCacheEntryDto(
    string CacheKey,
    string Version,
    DateTimeOffset FetchedAtUtc,
    string Source,
    int EntryCount);

public sealed record HotUpdateServiceStatus(
    bool ProxyEnabled,
    string? OfficialHotUpdateUrl,
    int CacheTtlSeconds,
    string CacheDirectory,
    bool HasUpstreamAuth,
    HotUpdateCacheEntryDto[] Entries);

public sealed partial class HotUpdateManifestService : IDisposable
{
    private const string DefaultUdidFallback = "000000000000000000000000000000000000";
    private const string UpstreamUserAgent = "SilverPalace/UE5-CL-0 (http-legacy) Windows/10.0.26300.1.256.64bit";
    private const string UpstreamAuthFileName = "upstream-auth.json";

    private static readonly HashSet<string> ExcludedForwardParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "uuid",
        "app_id",
        "channel_name",
        "channel_token",
        "hei_token",
        "auth_ver"
    };

    private sealed record UpstreamAuth(
        string HeiToken,
        string ChannelToken,
        string ChannelName,
        string AppId,
        string AuthVer);

    private sealed record CachedManifestEntry(
        string CacheKey,
        string Version,
        DateTimeOffset FetchedAtUtc,
        string Source,
        JsonElement DataElement);

    internal sealed class PersistedManifestEnvelope
    {
        public string CacheKey { get; set; } = "";
        public string Version { get; set; } = "";
        public DateTimeOffset FetchedAtUtc { get; set; }
        public string Source { get; set; } = "official";
        public JsonElement Data { get; set; }
    }

    internal sealed class PersistedAuthEnvelope
    {
        public string HeiToken { get; set; } = "";
        public string ChannelToken { get; set; } = "";
        public string ChannelName { get; set; } = "mobile";
        public string AppId { get; set; } = "silver";
        public string AuthVer { get; set; } = "V3";
    }

    private readonly DispatchOptions _options;
    private readonly HotUpdateCatalog _seedCatalog;
    private readonly TimeProvider _clock;
    private readonly ILogger<HotUpdateManifestService> _logger;
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly object _authLock = new();
    private UpstreamAuth? _persistedAuth;
    private UpstreamAuth? _harvestedCandidateAuth;
    private readonly ConcurrentDictionary<string, CachedManifestEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new(StringComparer.OrdinalIgnoreCase);

    [ActivatorUtilitiesConstructor]
    public HotUpdateManifestService(
        DispatchOptions options,
        HotUpdateCatalog seedCatalog,
        TimeProvider clock,
        ILogger<HotUpdateManifestService> logger)
        : this(options, seedCatalog, clock, logger, httpHandler: null)
    {
    }

    public HotUpdateManifestService(
        DispatchOptions options,
        HotUpdateCatalog seedCatalog,
        TimeProvider clock,
        ILogger<HotUpdateManifestService> logger,
        HttpMessageHandler? httpHandler)
    {
        _options = options;
        _seedCatalog = seedCatalog;
        _clock = clock;
        _logger = logger;
        _cacheDir = string.IsNullOrWhiteSpace(options.HotUpdateCacheDirectory)
            ? ""
            : Path.GetFullPath(options.HotUpdateCacheDirectory);

        var handler = httpHandler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        _http = new HttpClient(handler, disposeHandler: httpHandler is null)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(options.HotUpdateProxyTimeoutSeconds, 3, 120))
        };

        LoadPersistedAuth();
        LoadPersistedManifests();
    }

    public async Task<JsonElement> QueryManifestDataAsync(
        HttpContext context,
        string? branch,
        string? env,
        bool isLocalAccountToken,
        CancellationToken ct)
    {
        var query = context.Request.Query;
        var safeBranch = SanitizeSegment(branch, SanitizeSegment(_options.Branch, "1.0"));
        var safeEnv = SanitizeSegment(env, SanitizeSegment(_options.Tag, "Release"));
        var ver = query["ver"].FirstOrDefault() ?? "1.0.0.0";
        var plat = query["plat"].FirstOrDefault() ?? "Win64";
        var region = query["region"].FirstOrDefault() ?? "cn_release";
        var platform = query["platform"].FirstOrDefault() ?? "windows_release";
        var preDownload = query["preDownload"].FirstOrDefault() == "1";

        var udid = query["udid"].FirstOrDefault();
        var heiToken = query["hei_token"].FirstOrDefault();
        var uuid = query["uuid"].FirstOrDefault();
        var isStartupQuery = string.IsNullOrWhiteSpace(udid) &&
                             string.IsNullOrWhiteSpace(heiToken) &&
                             string.IsNullOrWhiteSpace(uuid);

        var cacheKey = isStartupQuery
            ? SanitizeSegment($"startup_{safeBranch}_{safeEnv}_{plat}_{region}_{platform}_{ver}", "startup")
            : SanitizeSegment($"formal_{safeBranch}_{safeEnv}_{plat}_{region}_{platform}_pre{(preDownload ? "1" : "0")}", "formal");

        var ttl = TimeSpan.FromSeconds(Math.Max(0, _options.HotUpdateCacheTtlSeconds));
        if (_options.HotUpdateProxyEnabled)
        {
            if (TryGetFreshCached(cacheKey, ttl, out var fresh))
                return fresh;

            var keyLock = _keyLocks.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
            await keyLock.WaitAsync(ct);
            try
            {
                if (TryGetFreshCached(cacheKey, ttl, out fresh))
                    return fresh;

                var fetched = isStartupQuery
                    ? await FetchStartupUpstreamAsync(safeBranch, safeEnv, context.Request.QueryString.Value ?? "", ct)
                    : await FetchFormalUpstreamAsync(safeBranch, safeEnv, query, isLocalAccountToken, ct);

                if (fetched is { } validData)
                {
                    var version = ExtractFirstVersion(validData);
                    var entry = new CachedManifestEntry(cacheKey, version, _clock.GetUtcNow(), "official", validData);
                    _cache[cacheKey] = entry;
                    PersistManifest(entry);
                    _logger.LogInformation(
                        "Cached official hot-update manifest key={CacheKey} ver={Version} entries={Count}",
                        cacheKey, version, validData.GetArrayLength());
                    return validData;
                }
            }
            finally
            {
                keyLock.Release();
            }
        }

        if (_cache.TryGetValue(cacheKey, out var stale))
        {
            _logger.LogWarning(
                "Serving cached hot-update manifest fallback key={CacheKey} ver={Version} fetchedAt={FetchedAt}",
                cacheKey, stale.Version, stale.FetchedAtUtc);
            return stale.DataElement;
        }

        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}";
        return BuildSeedFallbackData(baseUrl, ver, isStartupQuery);
    }

    public void TryHarvestCandidateTokens(
        string? heiToken,
        string? channelToken,
        string? channelName,
        string? appId)
    {
        if (string.IsNullOrWhiteSpace(heiToken) || string.IsNullOrWhiteSpace(channelToken))
            return;

        var candidate = new UpstreamAuth(
            heiToken.Trim(),
            channelToken.Trim(),
            string.IsNullOrWhiteSpace(channelName) ? DefaultChannelName() : channelName.Trim(),
            string.IsNullOrWhiteSpace(appId) ? DefaultAppId() : appId.Trim(),
            DefaultAuthVer());

        lock (_authLock)
        {
            _harvestedCandidateAuth = candidate;
        }
    }

    public void SetUpstreamAuth(
        string heiToken,
        string channelToken,
        string? channelName = null,
        string? appId = null,
        string? authVer = null)
    {
        if (string.IsNullOrWhiteSpace(heiToken) || string.IsNullOrWhiteSpace(channelToken))
            throw new ArgumentException("heiToken and channelToken are required.");

        var updated = new UpstreamAuth(
            heiToken.Trim(),
            channelToken.Trim(),
            string.IsNullOrWhiteSpace(channelName) ? DefaultChannelName() : channelName.Trim(),
            string.IsNullOrWhiteSpace(appId) ? DefaultAppId() : appId.Trim(),
            string.IsNullOrWhiteSpace(authVer) ? DefaultAuthVer() : authVer.Trim());

        lock (_authLock)
        {
            _persistedAuth = updated;
        }
        PersistAuth(updated);
    }

    public void InvalidateFreshness()
    {
        foreach (var kv in _cache)
        {
            _cache[kv.Key] = kv.Value with { FetchedAtUtc = DateTimeOffset.MinValue };
        }
    }

    public HotUpdateServiceStatus GetStatus()
    {
        bool hasAuth;
        lock (_authLock)
        {
            hasAuth = _persistedAuth is not null || _harvestedCandidateAuth is not null;
        }

        var entries = _cache.Values
            .OrderBy(static e => e.CacheKey, StringComparer.OrdinalIgnoreCase)
            .Select(static e => new HotUpdateCacheEntryDto(
                e.CacheKey,
                e.Version,
                e.FetchedAtUtc,
                e.Source,
                e.DataElement.ValueKind == JsonValueKind.Array ? e.DataElement.GetArrayLength() : 0))
            .ToArray();

        return new HotUpdateServiceStatus(
            _options.HotUpdateProxyEnabled,
            _options.OfficialHotUpdateUrl,
            _options.HotUpdateCacheTtlSeconds,
            _cacheDir,
            hasAuth,
            entries);
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var kv in _keyLocks)
        {
            kv.Value.Dispose();
        }
        _keyLocks.Clear();
    }

    private bool TryGetFreshCached(string cacheKey, TimeSpan ttl, out JsonElement data)
    {
        if (ttl > TimeSpan.Zero &&
            _cache.TryGetValue(cacheKey, out var entry) &&
            entry.FetchedAtUtc != DateTimeOffset.MinValue &&
            (_clock.GetUtcNow() - entry.FetchedAtUtc) < ttl)
        {
            data = entry.DataElement;
            return true;
        }
        data = default;
        return false;
    }

    private async Task<JsonElement?> FetchStartupUpstreamAsync(
        string safeBranch,
        string safeEnv,
        string rawQueryString,
        CancellationToken ct)
    {
        var baseUrl = (_options.OfficialHotUpdateUrl ?? "").TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            return null;

        var url = $"{baseUrl}/{safeBranch}/{safeEnv}/queryversionres{rawQueryString}";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("User-Agent", UpstreamUserAgent);
            using var rsp = await _http.SendAsync(req, ct);
            if (!rsp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Official startup queryversionres returned HTTP {Status}", (int)rsp.StatusCode);
                return null;
            }

            await using var stream = await rsp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;
            if (!IsUpstreamOk(root, out var dataEl, out var errorDesc))
            {
                _logger.LogWarning("Official startup queryversionres rejected: {Error}", errorDesc);
                return null;
            }
            return dataEl.Clone();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Official startup queryversionres request failed");
            return null;
        }
    }

    private async Task<JsonElement?> FetchFormalUpstreamAsync(
        string safeBranch,
        string safeEnv,
        IQueryCollection query,
        bool isLocalAccountToken,
        CancellationToken ct)
    {
        var baseUrl = (_options.OfficialHotUpdateUrl ?? "").TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            return null;

        var candidates = BuildAuthCandidates(query, isLocalAccountToken);
        if (candidates.Count == 0)
        {
            _logger.LogWarning("No official hot-update auth token available for formal queryversionres");
            return null;
        }

        foreach (var auth in candidates)
        {
            var qs = BuildFormalQueryString(query, auth);
            var url = $"{baseUrl}/{safeBranch}/{safeEnv}/queryversionres?{qs}";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                req.Headers.TryAddWithoutValidation("User-Agent", UpstreamUserAgent);
                using var rsp = await _http.SendAsync(req, ct);
                if (!rsp.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Official formal queryversionres returned HTTP {Status}", (int)rsp.StatusCode);
                    continue;
                }

                await using var stream = await rsp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var root = doc.RootElement;
                if (!IsUpstreamOk(root, out var dataEl, out var errorDesc))
                {
                    _logger.LogWarning("Official formal queryversionres rejected: {Error}", errorDesc);
                    continue;
                }

                if (!IsValidFormalData(dataEl))
                {
                    _logger.LogWarning("Official formal queryversionres returned empty or StartUp-only manifest; skipping");
                    continue;
                }

                bool shouldPersist = false;
                lock (_authLock)
                {
                    if (_persistedAuth != auth)
                    {
                        _persistedAuth = auth;
                        shouldPersist = true;
                    }
                }
                if (shouldPersist)
                {
                    PersistAuth(auth);
                    _logger.LogInformation("Updated persisted official hot-update auth token");
                }

                return dataEl.Clone();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "Official formal queryversionres network failure; aborting remaining auth candidates");
                break;
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Official formal queryversionres returned invalid JSON");
            }
        }

        return null;
    }

    private List<UpstreamAuth> BuildAuthCandidates(IQueryCollection query, bool isLocalAccountToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<UpstreamAuth>(3);

        void Add(UpstreamAuth? candidate)
        {
            if (candidate is null ||
                string.IsNullOrWhiteSpace(candidate.HeiToken) ||
                string.IsNullOrWhiteSpace(candidate.ChannelToken))
            {
                return;
            }
            var dedupeKey = $"{candidate.HeiToken}\n{candidate.ChannelToken}";
            if (seen.Add(dedupeKey))
                list.Add(candidate);
        }

        UpstreamAuth? incoming = null;
        var inHei = query["hei_token"].FirstOrDefault();
        var inCh = query["channel_token"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(inHei) && !string.IsNullOrWhiteSpace(inCh))
        {
            incoming = new UpstreamAuth(
                inHei.Trim(),
                inCh.Trim(),
                query["channel_name"].FirstOrDefault() is { Length: > 0 } cn ? cn.Trim() : DefaultChannelName(),
                query["app_id"].FirstOrDefault() is { Length: > 0 } ai ? ai.Trim() : DefaultAppId(),
                query["auth_ver"].FirstOrDefault() is { Length: > 0 } av ? av.Trim() : DefaultAuthVer());
        }

        UpstreamAuth? persisted;
        UpstreamAuth? harvested;
        lock (_authLock)
        {
            persisted = _persistedAuth;
            harvested = _harvestedCandidateAuth;
        }

        if (!isLocalAccountToken)
            Add(incoming);
        Add(persisted);
        Add(harvested);
        if (isLocalAccountToken)
            Add(incoming);

        return list;
    }

    private static string BuildFormalQueryString(IQueryCollection query, UpstreamAuth auth)
    {
        var sb = new StringBuilder(512);
        var hasUdid = false;

        void AppendParam(string key, string value)
        {
            if (sb.Length > 0) sb.Append('&');
            sb.Append(Uri.EscapeDataString(key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(value));
        }

        foreach (var pair in query)
        {
            if (ExcludedForwardParams.Contains(pair.Key))
                continue;

            foreach (var value in pair.Value)
            {
                var safeVal = value ?? "";
                if (string.Equals(pair.Key, "udid", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(safeVal))
                {
                    hasUdid = true;
                }
                AppendParam(pair.Key, safeVal);
            }
        }

        if (!hasUdid)
            AppendParam("udid", DefaultUdidFallback);

        AppendParam("app_id", auth.AppId);
        AppendParam("channel_name", auth.ChannelName);
        AppendParam("channel_token", auth.ChannelToken);
        AppendParam("hei_token", auth.HeiToken);
        if (!string.IsNullOrWhiteSpace(auth.AuthVer))
            AppendParam("auth_ver", auth.AuthVer);

        return sb.ToString();
    }

    private static bool IsUpstreamOk(JsonElement root, out JsonElement dataEl, out string errorDesc)
    {
        dataEl = default;
        if (root.ValueKind != JsonValueKind.Object)
        {
            errorDesc = "non-object root";
            return false;
        }

        var reqResult = root.TryGetProperty("ReqResult", out var rr) && rr.ValueKind == JsonValueKind.String
            ? rr.GetString()
            : null;
        if (!string.Equals(reqResult, "OK", StringComparison.Ordinal))
        {
            var errCode = root.TryGetProperty("ErrorCode", out var ec) ? ec.ToString() : "";
            var ext = root.TryGetProperty("Ext", out var ex) ? ex.ToString() : "";
            errorDesc = $"ReqResult={reqResult} ErrorCode={errCode} Ext={ext}";
            return false;
        }

        var errorCode = root.TryGetProperty("ErrorCode", out var errProp) && errProp.ValueKind == JsonValueKind.String
            ? errProp.GetString()
            : "";
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            errorDesc = $"ErrorCode={errorCode}";
            return false;
        }

        if (!root.TryGetProperty("Data", out dataEl) || dataEl.ValueKind != JsonValueKind.Array)
        {
            errorDesc = "missing Data array";
            return false;
        }

        errorDesc = "";
        return true;
    }

    private static bool IsValidFormalData(JsonElement dataEl)
    {
        if (dataEl.ValueKind != JsonValueKind.Array || dataEl.GetArrayLength() < 1)
            return false;

        var first = dataEl[0];
        if (first.ValueKind != JsonValueKind.Object)
            return false;

        if (!first.TryGetProperty("ver", out var verEl) ||
            verEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(verEl.GetString()))
        {
            return false;
        }

        if (!first.TryGetProperty("fileinfo", out var fileInfoEl) ||
            fileInfoEl.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in fileInfoEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var lang = item.TryGetProperty("language", out var langEl) && langEl.ValueKind == JsonValueKind.String
                ? langEl.GetString()
                : null;
            if (!string.Equals(lang, "StartUp", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string ExtractFirstVersion(JsonElement dataEl)
    {
        if (dataEl.ValueKind == JsonValueKind.Array &&
            dataEl.GetArrayLength() > 0 &&
            dataEl[0].ValueKind == JsonValueKind.Object &&
            dataEl[0].TryGetProperty("ver", out var verEl) &&
            verEl.ValueKind == JsonValueKind.String)
        {
            return verEl.GetString() ?? "";
        }
        return "";
    }

    private JsonElement BuildSeedFallbackData(string baseUrl, string ver, bool isStartupQuery)
    {
        var cdnAddr = !string.IsNullOrWhiteSpace(_seedCatalog.CdnAddr) ? _seedCatalog.CdnAddr : baseUrl;
        var cdnAddrs = _seedCatalog.CdnAddrs.Count > 0 ? _seedCatalog.CdnAddrs.ToList() : [cdnAddr];

        VersionResEntry entry;
        if (isStartupQuery && _seedCatalog.HasStartupManifest)
        {
            entry = new VersionResEntry
            {
                Ver = _seedCatalog.StartupVersion,
                Addr = cdnAddr,
                Addrs = cdnAddrs,
                EnableAuth = false,
                HotUpdate = true,
                Audit = false,
                HasPreDownload = false,
                TotalSize = _seedCatalog.StartupTotalSize,
                FileInfo = _seedCatalog.StartupFileInfo,
                ZipInfo = _seedCatalog.StartupZipInfo
            };
        }
        else if (_seedCatalog.HasManifest)
        {
            entry = new VersionResEntry
            {
                Ver = _seedCatalog.Version,
                Addr = cdnAddr,
                Addrs = cdnAddrs,
                EnableAuth = false,
                HotUpdate = true,
                Audit = false,
                HasPreDownload = false,
                TotalSize = _seedCatalog.TotalSize,
                FileInfo = _seedCatalog.FileInfo,
                ZipInfo = _seedCatalog.ZipInfo
            };
        }
        else
        {
            entry = new VersionResEntry
            {
                Ver = ver,
                Addr = baseUrl,
                Addrs = [baseUrl],
                EnableAuth = false,
                HotUpdate = false,
                Audit = false,
                HasPreDownload = false,
                TotalSize = 0,
                FileInfo = [],
                ZipInfo = []
            };
        }

        return SilverPalace.Serialization.AotJson.SerializeToElement(new[] { entry }, SilverPalace.Serialization.AotJson.Exact);
    }

    private void LoadPersistedAuth()
    {
        if (!string.IsNullOrWhiteSpace(_cacheDir))
        {
            var path = Path.Combine(_cacheDir, UpstreamAuthFileName);
            if (File.Exists(path))
            {
                try
                {
                    var env = SilverPalace.Serialization.AotJson.Deserialize<PersistedAuthEnvelope>(File.ReadAllBytes(path), SilverPalace.Serialization.AotJson.Exact);
                    if (env is not null &&
                        !string.IsNullOrWhiteSpace(env.HeiToken) &&
                        !string.IsNullOrWhiteSpace(env.ChannelToken))
                    {
                        _persistedAuth = new UpstreamAuth(
                            env.HeiToken.Trim(),
                            env.ChannelToken.Trim(),
                            string.IsNullOrWhiteSpace(env.ChannelName) ? DefaultChannelName() : env.ChannelName.Trim(),
                            string.IsNullOrWhiteSpace(env.AppId) ? DefaultAppId() : env.AppId.Trim(),
                            string.IsNullOrWhiteSpace(env.AuthVer) ? DefaultAuthVer() : env.AuthVer.Trim());
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    _logger.LogWarning(ex, "Failed to load persisted upstream hot-update auth from {Path}", path);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_options.OfficialHotUpdateHeiToken) &&
            !string.IsNullOrWhiteSpace(_options.OfficialHotUpdateChannelToken))
        {
            _persistedAuth = new UpstreamAuth(
                _options.OfficialHotUpdateHeiToken.Trim(),
                _options.OfficialHotUpdateChannelToken.Trim(),
                DefaultChannelName(),
                DefaultAppId(),
                DefaultAuthVer());
        }
    }

    private void LoadPersistedManifests()
    {
        if (string.IsNullOrWhiteSpace(_cacheDir) || !Directory.Exists(_cacheDir))
            return;

        foreach (var path in Directory.EnumerateFiles(_cacheDir, "manifest_*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    continue;

                var cacheKey = root.TryGetProperty("CacheKey", out var ck) && ck.ValueKind == JsonValueKind.String
                    ? ck.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(cacheKey))
                    continue;

                if (!root.TryGetProperty("Data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
                    continue;

                var version = root.TryGetProperty("Version", out var v) && v.ValueKind == JsonValueKind.String
                    ? (v.GetString() ?? "")
                    : ExtractFirstVersion(dataEl);
                var fetchedAt = root.TryGetProperty("FetchedAtUtc", out var f) && f.TryGetDateTimeOffset(out var dto)
                    ? dto
                    : DateTimeOffset.MinValue;
                var source = root.TryGetProperty("Source", out var s) && s.ValueKind == JsonValueKind.String
                    ? (s.GetString() ?? "official")
                    : "official";

                _cache[cacheKey] = new CachedManifestEntry(cacheKey, version, fetchedAt, source, dataEl.Clone());
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _logger.LogWarning(ex, "Failed to load persisted hot-update manifest from {Path}", path);
            }
        }
    }

    private void PersistAuth(UpstreamAuth auth)
    {
        if (string.IsNullOrWhiteSpace(_cacheDir))
            return;

        try
        {
            Directory.CreateDirectory(_cacheDir);
            var target = Path.Combine(_cacheDir, UpstreamAuthFileName);
            var payload = new PersistedAuthEnvelope
            {
                HeiToken = auth.HeiToken,
                ChannelToken = auth.ChannelToken,
                ChannelName = auth.ChannelName,
                AppId = auth.AppId,
                AuthVer = auth.AuthVer
            };
            WriteAtomicJson(target, payload);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to persist upstream hot-update auth");
        }
    }

    private void PersistManifest(CachedManifestEntry entry)
    {
        if (string.IsNullOrWhiteSpace(_cacheDir))
            return;

        try
        {
            Directory.CreateDirectory(_cacheDir);
            var target = Path.Combine(_cacheDir, $"manifest_{entry.CacheKey}.json");
            var payload = new PersistedManifestEnvelope
            {
                CacheKey = entry.CacheKey,
                Version = entry.Version,
                FetchedAtUtc = entry.FetchedAtUtc,
                Source = entry.Source,
                Data = entry.DataElement
            };
            WriteAtomicJson(target, payload);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to persist hot-update manifest key={CacheKey}", entry.CacheKey);
        }
    }

    private static void WriteAtomicJson<T>(string targetPath, T value)
    {
        var tempPath = targetPath + ".tmp";
        var bytes = SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(value, SilverPalace.Serialization.AotJson.Exact);
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, targetPath, overwrite: true);
    }

    private string DefaultChannelName() =>
        string.IsNullOrWhiteSpace(_options.OfficialHotUpdateChannelName) ? "mobile" : _options.OfficialHotUpdateChannelName.Trim();

    private string DefaultAppId() =>
        string.IsNullOrWhiteSpace(_options.OfficialHotUpdateAppId) ? "silver" : _options.OfficialHotUpdateAppId.Trim();

    private string DefaultAuthVer() =>
        string.IsNullOrWhiteSpace(_options.OfficialHotUpdateAuthVer) ? "V3" : _options.OfficialHotUpdateAuthVer.Trim();

    private static string SanitizeSegment(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        var cleaned = UnsafeSegmentChars().Replace(raw.Trim(), "_");
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeSegmentChars();
}
