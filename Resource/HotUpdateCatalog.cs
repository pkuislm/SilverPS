using System.Text.Json;

namespace SilverPalace.Resource;

public sealed record HotUpdatePakKey(int Id, string KeyBase64);

public sealed class HotUpdateCatalog
{
    public static HotUpdateCatalog Empty { get; } = new(
        false, "1.0.0.0", "", [], 0, [], [], [],
        false, "1.0.0.0", 0, [], []);

    public bool HasManifest { get; }
    public string Version { get; }
    public string CdnAddr { get; }
    public IReadOnlyList<string> CdnAddrs { get; }
    public long TotalSize { get; }
    public IReadOnlyList<JsonElement> FileInfo { get; }
    public IReadOnlyList<JsonElement> ZipInfo { get; }
    public IReadOnlyList<HotUpdatePakKey> PakKeys { get; }
    public bool HasStartupManifest { get; }
    public string StartupVersion { get; }
    public long StartupTotalSize { get; }
    public IReadOnlyList<JsonElement> StartupFileInfo { get; }
    public IReadOnlyList<JsonElement> StartupZipInfo { get; }

    private HotUpdateCatalog(
        bool hasManifest,
        string version,
        string cdnAddr,
        IReadOnlyList<string> cdnAddrs,
        long totalSize,
        IReadOnlyList<JsonElement> fileInfo,
        IReadOnlyList<JsonElement> zipInfo,
        IReadOnlyList<HotUpdatePakKey> pakKeys,
        bool hasStartupManifest,
        string startupVersion,
        long startupTotalSize,
        IReadOnlyList<JsonElement> startupFileInfo,
        IReadOnlyList<JsonElement> startupZipInfo)
    {
        HasManifest = hasManifest;
        Version = version;
        CdnAddr = cdnAddr;
        CdnAddrs = cdnAddrs;
        TotalSize = totalSize;
        FileInfo = fileInfo;
        ZipInfo = zipInfo;
        PakKeys = pakKeys;
        HasStartupManifest = hasStartupManifest;
        StartupVersion = startupVersion;
        StartupTotalSize = startupTotalSize;
        StartupFileInfo = startupFileInfo;
        StartupZipInfo = startupZipInfo;
    }

    public static HotUpdateCatalog LoadOrEmpty(string snapshotDirectory)
    {
        var path = Path.Combine(snapshotDirectory, "HotUpdate.json");
        if (!File.Exists(path)) return Empty;

        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        var version = root.GetProperty("version").GetString()
            ?? throw new InvalidDataException("HotUpdate.json missing 'version'.");
        var cdnAddr = root.TryGetProperty("addr", out var addrEl) && addrEl.ValueKind == JsonValueKind.String
            ? (addrEl.GetString() ?? "")
            : "";
        var cdnAddrs = root.TryGetProperty("addrs", out var addrsEl) && addrsEl.ValueKind == JsonValueKind.Array
            ? addrsEl.EnumerateArray()
                .Where(static e => e.ValueKind == JsonValueKind.String)
                .Select(static e => e.GetString() ?? "")
                .Where(static s => !string.IsNullOrWhiteSpace(s))
                .ToArray()
            : [];
        var totalSize = root.GetProperty("totalSize").GetInt64();
        var fileInfo = root.GetProperty("fileinfo").EnumerateArray().Select(static e => e.Clone()).ToArray();
        var zipInfo = root.GetProperty("zipinfo").EnumerateArray().Select(static e => e.Clone()).ToArray();
        var pakKeys = root.GetProperty("pakKeys").EnumerateArray()
            .Select(static e => new HotUpdatePakKey(
                e.GetProperty("id").GetInt32(),
                e.GetProperty("keyBase64").GetString() ?? ""))
            .Where(static k => k.Id >= 0 && k.KeyBase64.Length > 0)
            .ToArray();

        var hasStartup = false;
        var startupVersion = "1.0.0.0";
        long startupTotalSize = 0;
        IReadOnlyList<JsonElement> startupFileInfo = [];
        IReadOnlyList<JsonElement> startupZipInfo = [];
        if (root.TryGetProperty("startup", out var startupEl) && startupEl.ValueKind == JsonValueKind.Object)
        {
            hasStartup = true;
            startupVersion = startupEl.TryGetProperty("version", out var sv) && sv.ValueKind == JsonValueKind.String
                ? (sv.GetString() ?? "1.0.0.0")
                : "1.0.0.0";
            startupTotalSize = startupEl.TryGetProperty("totalSize", out var sts) && sts.ValueKind == JsonValueKind.Number
                ? sts.GetInt64()
                : 0;
            startupFileInfo = startupEl.TryGetProperty("fileinfo", out var sfi) && sfi.ValueKind == JsonValueKind.Array
                ? sfi.EnumerateArray().Select(static e => e.Clone()).ToArray()
                : [];
            startupZipInfo = startupEl.TryGetProperty("zipinfo", out var szi) && szi.ValueKind == JsonValueKind.Array
                ? szi.EnumerateArray().Select(static e => e.Clone()).ToArray()
                : [];
        }

        return new HotUpdateCatalog(
            true, version, cdnAddr, cdnAddrs, totalSize, fileInfo, zipInfo, pakKeys,
            hasStartup, startupVersion, startupTotalSize, startupFileInfo, startupZipInfo);
    }
}
