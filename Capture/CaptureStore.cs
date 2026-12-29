#nullable enable

using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SilverPalace.Capture;

/// <summary>
/// File-backed capture log. A compact index is appended for the UI; each full record is
/// kept as a separate JSON file so viewing a record does not deserialize every body.
/// The directory is dedicated to captures (it contains index.jsonl and records/).
/// </summary>
public sealed class CaptureStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly Regex IdPattern = new(
        "^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _root;
    private readonly string _records;
    private readonly string _index;
    private readonly int _maxRecords;

    public CaptureStore(CaptureOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.DataDirectory))
            throw new ArgumentException("Capture data directory is not configured.");
        _root = Path.GetFullPath(options.DataDirectory);
        _records = Path.Combine(_root, "records");
        _index = Path.Combine(_root, "index.jsonl");
        _maxRecords = options.MaxRecords;
        Directory.CreateDirectory(_records);
    }

    public string DataDirectory => _root;

    public static string NewId(DateTimeOffset now) =>
        $"{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}";

    public async Task AppendAsync(CaptureRecord record, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!IdPattern.IsMatch(record.Id))
            throw new ArgumentException("Invalid capture id.", nameof(record));

        byte[] body = SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(record, SilverPalace.Serialization.AotJson.Camel);
        await _gate.WaitAsync(token);
        try
        {
            string day = Path.Combine(_records, record.Id[..8]);
            Directory.CreateDirectory(day);
            string path = Path.Combine(day, record.Id + ".json");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(temporary, body, token);
            File.Move(temporary, path, overwrite: true);

            string line = SilverPalace.Serialization.AotJson.Serialize(ToSummary(record), SilverPalace.Serialization.AotJson.Camel) + "\n";
            await File.AppendAllTextAsync(_index, line, new UTF8Encoding(false), token);
            if (_maxRecords > 0) await PruneLockedAsync(token);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CaptureSummary>> ListAsync(
        int limit = 50, int offset = 0, string? route = null, string? outcome = null, CancellationToken token = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        offset = Math.Max(offset, 0);
        await _gate.WaitAsync(token);
        try
        {
            if (!File.Exists(_index)) return [];
            string[] lines = await File.ReadAllLinesAsync(_index, token);
            var result = new List<CaptureSummary>();
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                CaptureSummary? item;
                try { item = SilverPalace.Serialization.AotJson.Deserialize<CaptureSummary>(lines[i], SilverPalace.Serialization.AotJson.Camel); }
                catch (JsonException) { continue; }
                if (item is null) continue;
                if (!string.IsNullOrEmpty(route) && !item.Route.Equals(route, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(outcome) && !item.Outcome.Equals(outcome, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (offset-- > 0) continue;
                result.Add(item);
                if (result.Count >= limit) break;
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CaptureRecord?> GetAsync(string id, CancellationToken token = default)
    {
        if (!IdPattern.IsMatch(id)) return null;
        await _gate.WaitAsync(token);
        try
        {
            string path = Path.Combine(_records, id[..8], id + ".json");
            if (!File.Exists(path)) return null;
            try
            {
                return SilverPalace.Serialization.AotJson.Deserialize<CaptureRecord>(await File.ReadAllBytesAsync(path, token), SilverPalace.Serialization.AotJson.Camel);
            }
            catch (JsonException)
            {
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (Directory.Exists(_records)) Directory.Delete(_records, recursive: true);
            if (File.Exists(_index)) File.Delete(_index);
            Directory.CreateDirectory(_records);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PruneLockedAsync(CancellationToken token)
    {
        if (!File.Exists(_index)) return;
        string[] lines = await File.ReadAllLinesAsync(_index, token);
        if (lines.Length <= _maxRecords) return;

        int removeCount = lines.Length - _maxRecords;
        for (int i = 0; i < removeCount; i++)
        {
            CaptureSummary? old;
            try { old = SilverPalace.Serialization.AotJson.Deserialize<CaptureSummary>(lines[i], SilverPalace.Serialization.AotJson.Camel); }
            catch (JsonException) { continue; }
            if (old is null || !IdPattern.IsMatch(old.Id)) continue;
            string path = Path.Combine(_records, old.Id[..8], old.Id + ".json");
            if (File.Exists(path)) File.Delete(path);
        }

        string temporary = _index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary,
            string.Join("\n", lines.AsSpan(removeCount).ToArray()) + "\n",
            new UTF8Encoding(false), token);
        File.Move(temporary, _index, overwrite: true);
        token.ThrowIfCancellationRequested();
    }

    private static CaptureSummary ToSummary(CaptureRecord record) => new()
    {
        Id = record.Id,
        Mode = record.Mode,
        Route = record.Route,
        StartedAt = record.StartedAt,
        DurationMs = record.DurationMs,
        Outcome = record.Outcome,
        Error = record.Error,
        Method = record.Incoming.Method,
        Path = record.Incoming.Url,
        UpstreamUrl = record.Upstream?.Request.Url ?? "",
        HttpStatus = record.HttpStatus,
        Lys = record.Session is not null,
        Decrypted = record.Upstream?.LysResponse?.Decrypted == true,
        RequestBytes = DecodedLength(record.Upstream?.Request.BodyBase64) is > 0 and int sent
            ? sent
            : DecodedLength(record.Incoming.BodyBase64),
        ResponseBytes = DecodedLength(record.Upstream?.Response?.BodyBase64),
    };

    private static int DecodedLength(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return 0;
        try { return Convert.FromBase64String(base64).Length; }
        catch (FormatException) { return base64.Length * 3 / 4; }
    }
}
