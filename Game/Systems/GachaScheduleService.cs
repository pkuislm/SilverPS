using System.Text;
using System.Text.Json;
using Pb.Resource;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed record GachaPoolDefinition(
    uint Id,
    uint GachaTypeShare,
    uint PoolType,
    uint SortOrder,
    uint RebateGroupId,
    uint JumpActivityId,
    string Name,
    string TypeName,
    uint CurrencyId,
    string CurrencyName,
    uint SingleCost,
    uint MultCost,
    uint MaxDrawCount,
    uint SsrHardPity,
    uint SsrSoftPity,
    uint SsrUpHardPity,
    uint TakeSelfSelectDraws,
    IReadOnlyList<uint> UpFiveStarItemIds,
    IReadOnlyList<uint> UpFourStarItemIds,
    IReadOnlyList<string> UpFiveStarNames,
    IReadOnlyList<string> UpFourStarNames,
    IReadOnlyList<uint> DetailSsrItemIds,
    IReadOnlyList<uint> DetailSrItemIds,
    IReadOnlyList<uint> DetailRItemIds,
    bool PermanentByDefault,
    bool DefaultEnabled,
    uint DefaultStart,
    uint DefaultEnd);

public sealed class GachaScheduleService
{
    internal sealed class TypeRuleSpec
    {
        public uint CurrencyId { get; set; }
        public uint SingleCost { get; set; } = 1;
        public uint MultCost { get; set; } = 10;
        public uint MaxDrawCount { get; set; }
        public uint SsrHardPity { get; set; }
        public uint SsrSoftPity { get; set; }
        public uint SsrUpHardPity { get; set; }
        public bool PermanentByDefault { get; set; }
    }

    internal sealed class PoolWindowSpec
    {
        public bool Permanent { get; set; }
        public bool Enabled { get; set; }
        public string Start { get; set; } = "";
        public string End { get; set; } = "";
    }

    internal sealed class UnlistedWindowSpec
    {
        public bool Enabled { get; set; }
        public string Start { get; set; } = "";
        public string End { get; set; } = "";
    }

    internal sealed class GachaDefaultsDocument
    {
        public string PermanentStart { get; set; } = "";
        public UnlistedWindowSpec UnlistedLimited { get; set; } = new();
        public TypeRuleSpec DefaultTypeRule { get; set; } = new();
        public Dictionary<string, TypeRuleSpec> TypeRules { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, uint> SelfSelectDrawsByPool { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, PoolWindowSpec> Pools { get; set; } = new(StringComparer.Ordinal);
    }

    private readonly TimeProvider _clock;
    private readonly string? _filePath;
    private readonly object _gate = new();
    private readonly List<GachaPoolDefinition> _pools = [];
    private readonly Dictionary<uint, GachaPoolDefinition> _poolMap = [];
    private Dictionary<uint, ScheduleOverrideEntry> _overrides = [];
    private long _revision = 1;
    private string _loadedStamp = "";

    public GachaScheduleService(ITableManager tables, TimeProvider? clock = null, string? filePath = null)
    {
        _clock = clock ?? TimeProvider.System;
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);

        var defaultsDoc = LoadBaselineDefaults();
        var permStart = ParseUnixOrZero(defaultsDoc.PermanentStart);
        var unlistedStart = ParseUnixOrZero(defaultsDoc.UnlistedLimited.Start);
        var unlistedEnd = ParseUnixOrZero(defaultsDoc.UnlistedLimited.End);
        var tableMaxSsrPity = LoadTableSsrHardPity(tables);

        var zh = LoadZhTexts(tables);
        var typeNames = LoadTypeNames(tables, zh);
        var itemNames = LoadItemNames(tables, zh);
        var charNames = LoadCharacterNames(tables, zh);
        var charToItem = LoadCharacterItemMap(tables);

        if (tables.TryGet("C_GachaTable", out var gachaTable))
        {
            foreach (var row in gachaTable.Rows)
            {
                var id = ReadUInt32(row, "ID");
                if (id == 0) continue;
                var typeShare = ReadUInt32(row, "GachaTypeShare");
                var poolType = ReadUInt32(row, "PoolType");
                var sortOrder = ReadUInt32(row, "SortOrder");
                var rebateGroupId = ReadUInt32(row, "RebateGroupId");
                var jumpActivityId = ReadUInt32(row, "JumpActivityID");
                var nameId = ReadUInt64(row, "Name");
                var name = zh.GetValueOrDefault(nameId, $"#{id}");
                var typeName = typeNames.GetValueOrDefault(typeShare, $"#{typeShare}");

                var ssrChars = ReadUInt32List(row, "SSRCharacters");
                var ssrMotives = ReadUInt32List(row, "SSRMotives");
                var srChars = ReadUInt32List(row, "SRCharacters");
                var srMotives = ReadUInt32List(row, "SRMotives");
                var detailSsr = ReadUInt32List(row, "DetailSSRItems");
                var detailSr = ReadUInt32List(row, "DetailSRItems");
                var detailR = ReadUInt32List(row, "DetailRItems");

                var rule = defaultsDoc.TypeRules.TryGetValue(typeShare.ToString(), out var specific)
                    ? specific
                    : defaultsDoc.DefaultTypeRule;

                var isLimited = !rule.PermanentByDefault;
                var upFiveIds = new List<uint>();
                var upFiveNames = new List<string>();
                if (isLimited)
                {
                    if (poolType == 1)
                    {
                        foreach (var cid in ssrChars)
                        {
                            if (charToItem.TryGetValue(cid, out var itemId))
                                upFiveIds.Add(itemId);
                            upFiveNames.Add(charNames.GetValueOrDefault(cid, $"#{cid}"));
                        }
                    }
                    else
                    {
                        foreach (var mid in ssrMotives)
                        {
                            upFiveIds.Add(mid);
                            upFiveNames.Add(itemNames.GetValueOrDefault(mid, $"#{mid}"));
                        }
                    }
                }

                var upFourIds = new List<uint>();
                var upFourNames = new List<string>();
                if (isLimited)
                {
                    if (poolType == 1)
                    {
                        foreach (var cid in srChars)
                        {
                            if (charToItem.TryGetValue(cid, out var itemId))
                                upFourIds.Add(itemId);
                            upFourNames.Add(charNames.GetValueOrDefault(cid, $"#{cid}"));
                        }
                    }
                    else
                    {
                        foreach (var mid in srMotives)
                        {
                            upFourIds.Add(mid);
                            upFourNames.Add(itemNames.GetValueOrDefault(mid, $"#{mid}"));
                        }
                    }
                }

                var ssrHard = rule.SsrHardPity > 0 ? rule.SsrHardPity : tableMaxSsrPity;
                var takeSelfSelect = defaultsDoc.SelfSelectDrawsByPool.GetValueOrDefault(id.ToString());
                var currencyName = itemNames.GetValueOrDefault(rule.CurrencyId, $"#{rule.CurrencyId}");

                bool isPermanent, defaultEnabled;
                uint defaultStart, defaultEnd;
                if (defaultsDoc.Pools.TryGetValue(id.ToString(), out var poolSpec))
                {
                    isPermanent = poolSpec.Permanent;
                    defaultEnabled = poolSpec.Enabled;
                    defaultStart = ParseUnixOrZero(poolSpec.Start);
                    defaultEnd = poolSpec.Permanent
                        ? ScheduleDefaults.PermanentEndUnix
                        : ParseUnixOrZero(poolSpec.End);
                }
                else
                {
                    isPermanent = rule.PermanentByDefault;
                    defaultEnabled = rule.PermanentByDefault || defaultsDoc.UnlistedLimited.Enabled;
                    defaultStart = rule.PermanentByDefault ? permStart : unlistedStart;
                    defaultEnd = rule.PermanentByDefault ? ScheduleDefaults.PermanentEndUnix : unlistedEnd;
                }

                var def = new GachaPoolDefinition(
                    id, typeShare, poolType, sortOrder, rebateGroupId, jumpActivityId,
                    name, typeName, rule.CurrencyId, currencyName, rule.SingleCost, rule.MultCost,
                    rule.MaxDrawCount, ssrHard, rule.SsrSoftPity, rule.SsrUpHardPity, takeSelfSelect,
                    upFiveIds, upFourIds, upFiveNames, upFourNames,
                    detailSsr, detailSr, detailR,
                    isPermanent, defaultEnabled, defaultStart, defaultEnd);

                _pools.Add(def);
                _poolMap[id] = def;
            }
        }

        _pools.Sort(static (a, b) =>
        {
            var cmp = b.SortOrder.CompareTo(a.SortOrder);
            return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
        });

        if (_filePath is not null)
        {
            LoadFromDiskLocked();
        }
    }

    public uint Now => ScheduleTime.NowUnix(_clock);
    public IReadOnlyList<GachaPoolDefinition> Pools => _pools;

    public bool TryGetDefinition(uint poolId, out GachaPoolDefinition pool) =>
        _poolMap.TryGetValue(poolId, out pool!);

    public bool TryGetWindow(uint poolId, out ScheduleWindow window)
    {
        lock (_gate)
        {
            RefreshIfDiskChangedLocked();
            if (!_poolMap.TryGetValue(poolId, out var def))
            {
                window = default!;
                return false;
            }
            window = ResolveLocked(def);
            return true;
        }
    }

    public bool TryGetActiveWindow(uint poolId, uint now, out ScheduleWindow window)
    {
        if (TryGetWindow(poolId, out window) && ScheduleTime.IsActive(window, now))
            return true;
        window = default!;
        return false;
    }

    public GachaScheduleView Snapshot()
    {
        lock (_gate)
        {
            RefreshIfDiskChangedLocked();
            var rows = new List<GachaScheduleRow>(_pools.Count);
            foreach (var def in _pools)
            {
                var w = ResolveLocked(def);
                rows.Add(new GachaScheduleRow(
                    def.Id, def.Name, def.TypeName, def.GachaTypeShare, def.PoolType, def.SortOrder,
                    def.CurrencyId, def.CurrencyName, def.SingleCost, def.MultCost, def.MaxDrawCount,
                    def.SsrHardPity, def.SsrUpHardPity, def.TakeSelfSelectDraws,
                    def.UpFiveStarNames, def.UpFourStarNames,
                    def.PermanentByDefault, w.Enabled, w.StartTime, w.EndTime, w.Custom));
            }
            return new GachaScheduleView(_revision, Now, rows);
        }
    }

    public (GachaScheduleView View, IReadOnlyList<string> Summaries) Save(ScheduleEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Changes is null || request.Changes.Count == 0)
            throw new ArgumentException("没有需要保存的卡池修改。");

        var summaries = new List<string>(request.Changes.Count);
        lock (_gate)
        {
            if (_filePath is not null && ScheduleTime.FileStamp(_filePath) != _loadedStamp)
            {
                LoadFromDiskLocked();
                throw new ScheduleConflictException("卡池排期文件已在外部修改，请重新读取后再保存。");
            }
            if (request.Revision != _revision)
                throw new ScheduleConflictException("卡池排期已被其他操作修改，请重新读取后再保存。");

            var nextOverrides = new Dictionary<uint, ScheduleOverrideEntry>(_overrides);
            foreach (var change in request.Changes)
            {
                if (!_poolMap.TryGetValue(change.Id, out var def))
                    throw new ArgumentException($"未知卡池 ID：{change.Id}");

                if (change.Reset)
                {
                    nextOverrides.Remove(change.Id);
                    summaries.Add($"#{def.Id} {def.Name}: 恢复默认");
                    continue;
                }

                if (!ScheduleTime.IsValidWindow(change.Enabled, change.StartTime, change.EndTime))
                    throw new ArgumentException($"卡池 #{def.Id} ({def.Name}) 的排期无效，请填写完整时间且结束时间须晚于开始时间。");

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

            var rows = _pools.Select(def =>
            {
                var w = ResolveLocked(def);
                return new GachaScheduleRow(
                    def.Id, def.Name, def.TypeName, def.GachaTypeShare, def.PoolType, def.SortOrder,
                    def.CurrencyId, def.CurrencyName, def.SingleCost, def.MultCost, def.MaxDrawCount,
                    def.SsrHardPity, def.SsrUpHardPity, def.TakeSelfSelectDraws,
                    def.UpFiveStarNames, def.UpFourStarNames,
                    def.PermanentByDefault, w.Enabled, w.StartTime, w.EndTime, w.Custom);
            }).ToArray();

            return (new GachaScheduleView(_revision, Now, rows), summaries);
        }
    }

    private ScheduleWindow ResolveLocked(GachaPoolDefinition def)
    {
        if (_overrides.TryGetValue(def.Id, out var ov))
        {
            return new ScheduleWindow(
                def.Id,
                "gacha",
                ov.Enabled,
                ov.StartTime,
                ov.EndTime,
                def.PermanentByDefault,
                Custom: true);
        }
        return new ScheduleWindow(
            def.Id,
            "gacha",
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
                    if (uint.TryParse(key, out var id) && _poolMap.ContainsKey(id) && value is not null)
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
        catch { }
        finally
        {
            _loadedStamp = ScheduleTime.FileStamp(_filePath);
        }
    }

    private static GachaDefaultsDocument LoadBaselineDefaults()
    {
        var path = ConfigFileLocator.TryResolve("gacha-defaults.json");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Missing config/gacha-defaults.json.");
        return SilverPalace.Serialization.AotJson.Deserialize<GachaDefaultsDocument>(
            File.ReadAllText(path, Encoding.UTF8),
            SilverPalace.Serialization.AotJson.CamelIndented) ?? throw new InvalidDataException($"Failed to parse {path}.");
    }

    private static uint ParseUnixOrZero(string? text) =>
        ScheduleTime.TryParseBeijing(text, out var unix) && unix is > 0 and <= uint.MaxValue ? (uint)unix : 0u;

    private static uint LoadTableSsrHardPity(ITableManager tables)
    {
        if (tables.TryGet("P_GachaTable", out var table))
        {
            foreach (var row in table.Rows)
            {
                var v = ReadUInt32(row, "SSRMaxDrawCount");
                if (v > 0) return v;
            }
        }
        return 80u;
    }

    private static uint ReadUInt32(TableRow row, string col) =>
        row.TryGet<uint>(col, out var u) ? u :
        row.TryGet<int>(col, out var i) && i >= 0 ? (uint)i : 0u;

    private static ulong ReadUInt64(TableRow row, string col) =>
        row.TryGet<ulong>(col, out var u) ? u :
        row.TryGet<uint>(col, out var u32) ? u32 : 0UL;

    private static List<uint> ReadUInt32List(TableRow row, string col) =>
        row.TryGet<IReadOnlyList<uint>>(col, out var list) && list is not null
            ? list.Where(static x => x != 0).ToList()
            : [];

    private static Dictionary<ulong, string> LoadZhTexts(ITableManager tables)
    {
        var map = new Dictionary<ulong, string>();
        try
        {
            if (!tables.TryGet("c_zh", out var table)) return map;
            foreach (var row in table.Rows)
            {
                var id = ReadUInt64(row, "ID");
                if (id == 0) continue;
                var text = row.TryGet<ReadOnlyMemory<byte>>("TransInfo", out var bytes)
                    ? Encoding.UTF8.GetString(bytes.Span)
                    : (row.TryGet<string>("TransInfo", out var s) ? s : "");
                if (!string.IsNullOrEmpty(text)) map[id] = text;
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<uint, string> LoadTypeNames(ITableManager tables, Dictionary<ulong, string> zh)
    {
        var map = new Dictionary<uint, string>();
        try
        {
            if (!tables.TryGet("C_GachaTypeShare", out var table)) return map;
            foreach (var row in table.Rows)
            {
                var id = ReadUInt32(row, "ID");
                var desc = ReadUInt64(row, "TypeDesc");
                if (id != 0 && zh.TryGetValue(desc, out var name) && !string.IsNullOrEmpty(name))
                    map[id] = name;
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<uint, string> LoadItemNames(ITableManager tables, Dictionary<ulong, string> zh)
    {
        var map = new Dictionary<uint, string>();
        try
        {
            if (!tables.TryGet("C_ItemUITable", out var table)) return map;
            foreach (var row in table.Rows)
            {
                var id = ReadUInt32(row, "ID");
                var nameId = ReadUInt64(row, "Name");
                if (id != 0 && zh.TryGetValue(nameId, out var name) && !string.IsNullOrEmpty(name))
                    map[id] = name;
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<uint, string> LoadCharacterNames(ITableManager tables, Dictionary<ulong, string> zh)
    {
        var map = new Dictionary<uint, string>();
        try
        {
            if (!tables.TryGet("C_CharacterClientTable", out var table)) return map;
            foreach (var row in table.Rows)
            {
                var id = ReadUInt32(row, "ID");
                var nameId = ReadUInt64(row, "Name");
                if (id != 0 && zh.TryGetValue(nameId, out var name) && !string.IsNullOrEmpty(name))
                    map[id] = name;
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<uint, uint> LoadCharacterItemMap(ITableManager tables)
    {
        var map = new Dictionary<uint, uint>();
        try
        {
            if (!tables.TryGet(TableNames.Items, out _)) return map;
            foreach (var item in tables.Rows<P_ItemTable>())
            {
                if (item.UseType == 6 && item.Param.Count == 1 && item.Param[0] != 0)
                    map.TryAdd(item.Param[0], item.ID);
            }
        }
        catch { }
        return map;
    }
}
