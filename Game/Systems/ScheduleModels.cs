using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SilverPalace.Game.Systems;

public static class ScheduleDefaults
{
    public const uint PermanentEndUnix = 4102415999u;       // 2099-12-31 23:59:59 UTC+8
    public const uint PermanentThresholdUnix = 4102343999u; // Anything >= this counts as permanent end
}

public sealed record ScheduleWindow(
    uint Id,
    string Kind,
    bool Enabled,
    uint StartTime,
    uint EndTime,
    bool PermanentByDefault,
    bool Custom);

public sealed record ScheduleChange(
    uint Id,
    bool Enabled,
    uint StartTime,
    uint EndTime,
    bool Reset = false);

public sealed record ScheduleEditRequest(
    long Revision,
    IReadOnlyList<ScheduleChange> Changes);

public sealed record ActivityScheduleRow(
    uint Id,
    string Kind,
    string Name,
    uint Type,
    uint SortId,
    bool PermanentByDefault,
    bool Enabled,
    uint StartTime,
    uint EndTime,
    bool Custom);

public sealed record ActivityScheduleView(
    long Revision,
    uint Now,
    IReadOnlyList<ActivityScheduleRow> Activities);

public sealed record GachaScheduleRow(
    uint Id,
    string Name,
    string TypeName,
    uint GachaTypeShare,
    uint PoolType,
    uint SortOrder,
    uint CurrencyId,
    string CurrencyName,
    uint SingleCost,
    uint MultCost,
    uint MaxDrawCount,
    uint SsrHardPity,
    uint SsrUpHardPity,
    uint TakeSelfSelectDraws,
    IReadOnlyList<string> UpFiveStarNames,
    IReadOnlyList<string> UpFourStarNames,
    bool PermanentByDefault,
    bool Enabled,
    uint StartTime,
    uint EndTime,
    bool Custom);

public sealed record GachaScheduleView(
    long Revision,
    uint Now,
    IReadOnlyList<GachaScheduleRow> Pools);

public sealed class ScheduleOverrideEntry
{
    public bool Enabled { get; set; }
    public uint StartTime { get; set; }
    public uint EndTime { get; set; }
}

public sealed class ScheduleFileDocument
{
    public long Revision { get; set; } = 1;
    public Dictionary<string, ScheduleOverrideEntry> Overrides { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ScheduleConflictException(string message) : InvalidOperationException(message);

public static class ScheduleJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}

public static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteText(string path, string content)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var temp = $"{full}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, content, Utf8NoBom);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

public static class ScheduleTime
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    public static uint NowUnix(TimeProvider clock)
    {
        var s = clock.GetUtcNow().ToUnixTimeSeconds();
        return s <= 0 ? 0u : s >= uint.MaxValue ? uint.MaxValue : (uint)s;
    }

    public static string FormatBeijing(uint unixSeconds)
    {
        if (unixSeconds == 0) return "未设置";
        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(BeijingOffset).ToString("yyyy-MM-dd HH:mm:ss");
    }

    public static bool TryParseBeijing(string? text, out long unixSeconds)
    {
        unixSeconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!DateTime.TryParseExact(text.Trim(),
                ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy/MM/dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss"],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var dt))
            return false;
        var dto = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), BeijingOffset);
        unixSeconds = dto.ToUnixTimeSeconds();
        return unixSeconds > 0;
    }

    public static bool IsActive(ScheduleWindow window, uint now) =>
        window.Enabled && window.StartTime > 0 && window.EndTime > window.StartTime &&
        now >= window.StartTime && now < window.EndTime;

    public static bool IsValidWindow(bool enabled, uint startTime, uint endTime)
    {
        var needsDates = enabled || startTime > 0 || endTime > 0;
        return !needsDates || (startTime > 0 && endTime > startTime);
    }

    public static string FileStamp(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "missing";
        }
        catch
        {
            return "error";
        }
    }
}
