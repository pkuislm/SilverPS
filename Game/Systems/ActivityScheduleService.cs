using System.Text;
using System.Text.Json;
using Pb.Resource;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed class ActivityScheduleService
{
    private sealed record DefaultEntry(
        uint Id,
        string Kind,
        string Name,
        uint Type,
        uint SortId,
        bool PermanentByDefault,
        bool DefaultEnabled,
        uint DefaultStart,
        uint DefaultEnd);

    internal sealed class WindowSpec
    {
        public bool Enabled { get; set; }
        public string Start { get; set; } = "";
        public string End { get; set; } = "";
    }

    internal sealed class ActivityDefaultsDocument
    {
        public string PermanentStart { get; set; } = "";
        public WindowSpec UnlistedLimited { get; set; } = new();
        public Dictionary<string, WindowSpec> Activities { get; set; } = new(StringComparer.Ordinal);
    }

    private readonly TimeProvider _clock;
    private readonly string? _filePath;
    private readonly object _gate = new();
    private readonly List<DefaultEntry> _defaults = [];
    private readonly Dictionary<uint, DefaultEntry> _defaultMap = [];
    private Dictionary<uint, ScheduleOverrideEntry> _overrides = [];
    private long _revision = 1;
    private string _loadedStamp = "";

    public ActivityScheduleService(ITableManager tables, TimeProvider? clock = null, string? filePath = null)
    {
        _clock = clock ?? TimeProvider.System;
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);

        var defaultsDoc = LoadBaselineDefaults();
        var permStart = ParseUnixOrZero(defaultsDoc.PermanentStart);
        var unlistedStart = ParseUnixOrZero(defaultsDoc.UnlistedLimited.Start);
        var unlistedEnd = ParseUnixOrZero(defaultsDoc.UnlistedLimited.End);
        var activityNames = LoadActivityTransNames(tables);
        var gachaCharTokens = LoadGachaCharacterTokens(tables);

        if (tables.TryGet("P_NewActivityTable", out _))
        {
            var rawRows = tables.Rows<P_NewActivityTable>()
                .Where(static r => r.Invalid == 0)
                .OrderBy(static r => r.SortID)
                .ThenBy(static r => r.ID)
                .ToArray();

            var baseNames = new Dictionary<uint, string>(rawRows.Length);
            var bgTokens = new Dictionary<uint, string>(rawRows.Length);
            var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var row in rawRows)
            {
                var baseName = LookupName(tables, "c_zh", row.Name)
                    ?? LookupName(tables, "c_task_zh", row.Name)
                    ?? activityNames.GetValueOrDefault(row.Name)
                    ?? $"活动 #{row.ID}";
                baseNames[row.ID] = baseName;
                nameCounts[baseName] = nameCounts.GetValueOrDefault(baseName) + 1;
                bgTokens[row.ID] = ExtractTrailingToken(row.BGPath.ToStringUtf8());
            }

            foreach (var row in rawRows)
            {
                var name = baseNames[row.ID];
                if (nameCounts.GetValueOrDefault(name) > 1)
                {
                    var token = bgTokens[row.ID];
                    if (token.Length > 0 && gachaCharTokens.TryGetValue(token, out var charName))
                        name = $"{name}（{charName}）";
                    else if (token.Length > 0 &&
                             rawRows.Any(other => other.ID != row.ID &&
                                                  baseNames[other.ID] == name &&
                                                  !string.Equals(bgTokens[other.ID], token, StringComparison.OrdinalIgnoreCase)))
                        name = $"{name}（{token}）";
                }

                var isPermanent = row.ShowUnlimitedActivityInLimitedTab != 0;
                bool enabled;
                uint start, end;
                if (isPermanent)
                {
                    enabled = true;
                    start = permStart;
                    end = ScheduleDefaults.PermanentEndUnix;
                }
                else if (defaultsDoc.Activities.TryGetValue(row.ID.ToString(), out var spec))
                {
                    enabled = spec.Enabled;
                    start = ParseUnixOrZero(spec.Start);
                    end = ParseUnixOrZero(spec.End);
                }
                else
                {
                    enabled = defaultsDoc.UnlistedLimited.Enabled;
                    start = unlistedStart;
                    end = unlistedEnd;
                }

                var entry = new DefaultEntry(row.ID, "activity", name, row.Type, row.SortID, isPermanent, enabled, start, end);
                _defaults.Add(entry);
                _defaultMap[entry.Id] = entry;
            }
        }

        if (tables.TryGet("P_AbyssTable", out _))
        {
            var abyssNames = LoadAbyssNames(tables);
            foreach (var row in tables.Rows<P_AbyssTable>().OrderBy(static r => r.ID))
            {
                var startText = row.StartTime.ToStringUtf8().Trim();
                var endText = row.EndTime.ToStringUtf8().Trim();
                var hasStart = ScheduleTime.TryParseBeijing(startText, out var parsedStart);
                var hasEnd = ScheduleTime.TryParseBeijing(endText, out var parsedEnd);
                var isPermanent = row.EndTimeType == 0 && !hasEnd;
                var start = isPermanent ? (hasStart ? (uint)parsedStart : permStart) : (hasStart ? (uint)parsedStart : permStart);
                var end = isPermanent ? ScheduleDefaults.PermanentEndUnix : (hasEnd ? (uint)parsedEnd : unlistedEnd);
                var label = abyssNames.TryGetValue(row.ID, out var localized)
                    ? $"{localized} #{row.ID}"
                    : $"#{row.ID}";

                var entry = new DefaultEntry(row.ID, "abyss", label, 0, 9000 + row.ID, isPermanent, true, start, end);
                _defaults.Add(entry);
                _defaultMap[entry.Id] = entry;
            }
        }

        if (_filePath is not null)
        {
            LoadFromDiskLocked();
        }
    }

    public uint Now => ScheduleTime.NowUnix(_clock);

    public bool TryGetWindow(uint id, out ScheduleWindow window)
    {
        lock (_gate)
        {
            RefreshIfDiskChangedLocked();
            if (!_defaultMap.TryGetValue(id, out var def))
            {
                window = default!;
                return false;
            }
            window = ResolveLocked(def);
            return true;
        }
    }

    public bool TryGetActiveWindow(uint id, uint now, out ScheduleWindow window)
    {
        if (TryGetWindow(id, out window) && ScheduleTime.IsActive(window, now))
            return true;
        window = default!;
        return false;
    }

    public bool IsActive(uint id) => TryGetActiveWindow(id, Now, out _);

    public ActivityScheduleView Snapshot()
    {
        lock (_gate)
        {
            RefreshIfDiskChangedLocked();
            var rows = new List<ActivityScheduleRow>(_defaults.Count);
            foreach (var def in _defaults)
            {
                var w = ResolveLocked(def);
                rows.Add(new ActivityScheduleRow(
                    def.Id,
                    def.Kind,
                    def.Name,
                    def.Type,
                    def.SortId,
                    def.PermanentByDefault,
                    w.Enabled,
                    w.StartTime,
                    w.EndTime,
                    w.Custom));
            }
            return new ActivityScheduleView(_revision, Now, rows);
        }
    }

    public (ActivityScheduleView View, IReadOnlyList<string> Summaries) Save(ScheduleEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Changes is null || request.Changes.Count == 0)
            throw new ArgumentException("没有需要保存的活动修改。");

        var summaries = new List<string>(request.Changes.Count);
        lock (_gate)
        {
            if (_filePath is not null && ScheduleTime.FileStamp(_filePath) != _loadedStamp)
            {
                LoadFromDiskLocked();
                throw new ScheduleConflictException("活动排期文件已在外部修改，请重新读取后再保存。");
            }
            if (request.Revision != _revision)
                throw new ScheduleConflictException("活动排期已被其他操作修改，请重新读取后再保存。");

            var nextOverrides = new Dictionary<uint, ScheduleOverrideEntry>(_overrides);
            foreach (var change in request.Changes)
            {
                if (!_defaultMap.TryGetValue(change.Id, out var def))
                    throw new ArgumentException($"未知活动 ID：{change.Id}");

                if (change.Reset)
                {
                    nextOverrides.Remove(change.Id);
                    summaries.Add($"#{def.Id} {def.Name}: 恢复默认");
                    continue;
                }

                if (!ScheduleTime.IsValidWindow(change.Enabled, change.StartTime, change.EndTime))
                    throw new ArgumentException($"活动 #{def.Id} ({def.Name}) 的排期无效，请填写完整时间且结束时间须晚于开始时间。");

                var start = change.StartTime;
                var end = change.EndTime;
                if (!change.Enabled && start == 0 && end == 0)
                {
                    if (nextOverrides.TryGetValue(change.Id, out var prev) && prev.StartTime > 0 && prev.EndTime > prev.StartTime)
                    {
                        start = prev.StartTime;
                        end = prev.EndTime;
                    }
                    else
                    {
                        start = def.DefaultStart;
                        end = def.DefaultEnd;
                    }
                }

                nextOverrides[change.Id] = new ScheduleOverrideEntry
                {
                    Enabled = change.Enabled,
                    StartTime = start,
                    EndTime = end
                };
                var stateLabel = change.Enabled ? "启用" : "关闭";
                summaries.Add($"#{def.Id} {def.Name}: {stateLabel} [{ScheduleTime.FormatBeijing(start)} ~ {ScheduleTime.FormatBeijing(end)}]");
            }

            var nextRevision = _revision + 1;
            if (_filePath is not null)
            {
                var doc = new ScheduleFileDocument
                {
                    Revision = nextRevision,
                    Overrides = nextOverrides.OrderBy(static kv => kv.Key)
                        .ToDictionary(static kv => kv.Key.ToString(), static kv => kv.Value, StringComparer.Ordinal)
                };
                AtomicFile.WriteText(_filePath, SilverPalace.Serialization.AotJson.Serialize(doc, SilverPalace.Serialization.AotJson.CamelIndented));
                _loadedStamp = ScheduleTime.FileStamp(_filePath);
            }

            _overrides = nextOverrides;
            _revision = nextRevision;

            var rows = _defaults.Select(def =>
            {
                var w = ResolveLocked(def);
                return new ActivityScheduleRow(def.Id, def.Kind, def.Name, def.Type, def.SortId,
                    def.PermanentByDefault, w.Enabled, w.StartTime, w.EndTime, w.Custom);
            }).ToArray();

            return (new ActivityScheduleView(_revision, Now, rows), summaries);
        }
    }

    private ScheduleWindow ResolveLocked(DefaultEntry def)
    {
        if (_overrides.TryGetValue(def.Id, out var ov))
        {
            return new ScheduleWindow(
                def.Id,
                def.Kind,
                ov.Enabled,
                ov.StartTime,
                ov.EndTime,
                def.PermanentByDefault,
                Custom: true);
        }
        return new ScheduleWindow(
            def.Id,
            def.Kind,
            def.DefaultEnabled,
            def.DefaultStart,
            def.DefaultEnd,
            def.PermanentByDefault,
            Custom: false);
    }

    private void RefreshIfDiskChangedLocked()
    {
        if (_filePath is null) return;
        if (ScheduleTime.FileStamp(_filePath) != _loadedStamp)
            LoadFromDiskLocked();
    }

    private void LoadFromDiskLocked()
    {
        if (_filePath is null) return;
        if (!File.Exists(_filePath))
        {
            _overrides = [];
            _revision = 1;
            _loadedStamp = "missing";
            return;
        }
        try
        {
            var raw = File.ReadAllText(_filePath, Encoding.UTF8);
            var doc = SilverPalace.Serialization.AotJson.Deserialize<ScheduleFileDocument>(raw, SilverPalace.Serialization.AotJson.CamelIndented);
            var map = new Dictionary<uint, ScheduleOverrideEntry>();
            if (doc?.Overrides is not null)
            {
                foreach (var (key, value) in doc.Overrides)
                {
                    if (uint.TryParse(key, out var id) && _defaultMap.ContainsKey(id) && value is not null)
                    {
                        map[id] = new ScheduleOverrideEntry
                        {
                            Enabled = value.Enabled,
                            StartTime = value.StartTime,
                            EndTime = value.EndTime
                        };
                    }
                }
            }
            _overrides = map;
            _revision = Math.Max(1L, doc?.Revision ?? 1L);
        }
        catch
        {
            // Keep previous in-memory state if the file is temporarily unreadable.
        }
        finally
        {
            _loadedStamp = ScheduleTime.FileStamp(_filePath);
        }
    }

    private static ActivityDefaultsDocument LoadBaselineDefaults()
    {
        var path = ConfigFileLocator.TryResolve("activity-defaults.json");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Missing config/activity-defaults.json.");
        return SilverPalace.Serialization.AotJson.Deserialize<ActivityDefaultsDocument>(
            File.ReadAllText(path, Encoding.UTF8),
            SilverPalace.Serialization.AotJson.CamelIndented) ?? throw new InvalidDataException($"Failed to parse {path}.");
    }

    private static uint ParseUnixOrZero(string? text) =>
        ScheduleTime.TryParseBeijing(text, out var unix) && unix is > 0 and <= uint.MaxValue ? (uint)unix : 0u;

    private static Dictionary<ulong, string> LoadActivityTransNames(ITableManager tables)
    {
        var map = new Dictionary<ulong, string>();
        if (!tables.TryGet("C_Trans_Activity", out var table)) return map;
        foreach (var row in table.Rows)
        {
            if (!row.TryGet<ulong>("TransIndex", out var id) &&
                (!row.TryGet<uint>("TransIndex", out var id32) || (id = id32) == 0))
                continue;
            if (!row.Has("ZH")) continue;
            var text = row.GetText("ZH");
            if (!string.IsNullOrWhiteSpace(text))
                map[id] = text;
        }
        return map;
    }

    private static Dictionary<uint, string> LoadAbyssNames(ITableManager tables)
    {
        var map = new Dictionary<uint, string>();
        if (!tables.TryGet("C_AbyssTable", out var table)) return map;
        foreach (var row in table.Rows)
        {
            if (!row.TryGet<uint>("ID", out var id) || id == 0) continue;
            var nameId = row.TryGet<ulong>("AbyssName", out var u64) ? u64 :
                row.TryGet<uint>("AbyssName", out var u32) ? u32 : 0UL;
            var name = LookupName(tables, "c_zh", nameId);
            if (!string.IsNullOrWhiteSpace(name))
                map[id] = name;
        }
        return map;
    }

    private static Dictionary<string, string> LoadGachaCharacterTokens(ITableManager tables)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!tables.TryGet("C_CharacterClientTable", out var charTable)) return map;

        var charNames = new Dictionary<uint, string>();
        foreach (var row in charTable.Rows)
        {
            if (!row.TryGet<uint>("ID", out var id) || id == 0) continue;
            var nameId = row.TryGet<ulong>("Name", out var u64) ? u64 :
                row.TryGet<uint>("Name", out var u32) ? u32 : 0UL;
            var name = LookupName(tables, "c_zh", nameId);
            if (string.IsNullOrWhiteSpace(name)) continue;
            charNames[id] = name;
            if (row.Has("NameIcon"))
            {
                var icon = row.GetText("NameIcon").Trim();
                if (icon.Length > 0) map.TryAdd(icon, name);
            }
        }

        if (tables.TryGet("C_GachaTable", out var gachaTable))
        {
            foreach (var row in gachaTable.Rows)
            {
                if (!row.TryGet<IReadOnlyList<uint>>("SSRCharacters", out var ssr) || ssr is not { Count: 1 })
                    continue;
                if (!charNames.TryGetValue(ssr[0], out var name))
                    continue;
                if (row.Has("PageImg"))
                {
                    var token = ExtractTrailingToken(row.GetText("PageImg"));
                    if (token.Length > 0) map.TryAdd(token, name);
                }
                if (row.Has("BGUMGName"))
                {
                    var token = ExtractTrailingToken(row.GetText("BGUMGName"));
                    if (token.Length > 0) map.TryAdd(token, name);
                }
            }
        }

        return map;
    }

    private static string ExtractTrailingToken(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        var dot = name.IndexOf('.');
        if (dot >= 0) name = name[..dot];
        var underscore = name.LastIndexOf('_');
        return underscore >= 0 && underscore + 1 < name.Length ? name[(underscore + 1)..] : name;
    }

    private static string? LookupName(ITableManager tables, string tableName, ulong textId)
    {
        // The text table's numeric index accepts both uint32 and uint64 keys.
        if (textId == 0 || !tables.TryGet(tableName, out var table) ||
            table.Row(textId) is not { } row || !row.Has("TransInfo")) return null;
        var text = row.GetText("TransInfo");
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
