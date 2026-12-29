using System.Text.Json;
using SilverPalace.Resource;

namespace SilverPalace.Game.Battle;

public sealed class MonsterAttributeCatalog
{
    private sealed record MonsterInherentInfo(
        bool IsBoss,
        bool IsHeavy,
        int DefHeaviness,
        uint StunPursuit,
        uint DeadPursuit);

    private sealed record BattleMonsterAttrMeta(
        string MonsterType,
        uint InherentAttributeId,
        uint MonsterLevelId,
        int HealthBarType);

    internal sealed class MonsterAttributesDocument
    {
        public Dictionary<string, Dictionary<string, long>> Archetypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long[][]> Rows { get; set; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<uint, (int Tag, long Value)[]> _rows = [];
    private readonly Dictionary<string, (int Tag, long Value)[]> _archetypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, MonsterInherentInfo> _inherent = [];
    private readonly Dictionary<uint, BattleMonsterAttrMeta> _battleAttrs = [];
    private readonly uint[] _knownAttrIds;

    public int MappedAttributeCount => _battleAttrs.Count;
    public IReadOnlyCollection<uint> KnownAttributeIds => _knownAttrIds;

    public MonsterAttributeCatalog(ITableManager tables, string? configPath = null, string? battleMonstersPath = null)
    {
        var path = configPath ?? ConfigFileLocator.TryResolve("monster-attributes.json");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("Missing config/monster-attributes.json (server-only S_MonsterAttributeTable data).");

        var doc = SilverPalace.Serialization.AotJson.Deserialize<MonsterAttributesDocument>(
            File.ReadAllText(path), SilverPalace.Serialization.AotJson.Exact)
            ?? throw new InvalidDataException($"Failed to parse {path}.");

        foreach (var (name, fields) in doc.Archetypes)
        {
            var pairs = new List<(int Tag, long Value)>(fields.Count);
            foreach (var (tagText, value) in fields)
            {
                if (int.TryParse(tagText, out var tag))
                    pairs.Add((tag, value));
            }
            pairs.Sort(static (a, b) => a.Tag.CompareTo(b.Tag));
            _archetypes[name] = pairs.ToArray();
        }

        foreach (var (attrText, entries) in doc.Rows)
        {
            if (!uint.TryParse(attrText, out var attrId) || entries == null) continue;
            var pairs = new List<(int Tag, long Value)>(entries.Length);
            foreach (var entry in entries)
            {
                if (entry is { Length: >= 2 })
                    pairs.Add((checked((int)entry[0]), entry[1]));
            }
            _rows[attrId] = pairs.ToArray();
        }

        if (!_archetypes.ContainsKey("standard") || !_archetypes.ContainsKey("boss"))
            throw new InvalidDataException($"{path} must define at least 'standard' and 'boss' archetypes.");

        LoadInherentAttributes(tables);

        var bmPath = battleMonstersPath
            ?? (!string.IsNullOrWhiteSpace(tables.SnapshotDirectory)
                ? Path.Combine(tables.SnapshotDirectory, "BattleMonsters.json")
                : null);
        if (!string.IsNullOrWhiteSpace(bmPath) && File.Exists(bmPath))
            LoadBattleMonsters(bmPath);

        _knownAttrIds = _rows.Keys.Union(_battleAttrs.Keys).Order().ToArray();
    }

    // Client sub_145F5A3B0 already applies C_MonsterAttributeGrowthTable and C_MonsterAttributeScaleTable
    // using AttributeGrowthID (tag 3) and the monster's actual level, so SC_Get_Battle_Data_Rsp (20909)
    // always sends the static Lv1 base S_MonsterAttributeTable row regardless of worldLevel.
    public (int Tag, long Value)[] BuildRow(uint attrId, uint worldLevel = 1, uint monsterLevelId = 0)
    {
        _ = worldLevel;
        _ = monsterLevelId;

        if (_rows.TryGetValue(attrId, out var exact))
            return exact;

        var baseRow = PickArchetype(attrId);
        var rowId = attrId >= 1000
            ? (long)attrId * 1000L + 1L
            : (long)attrId * 1000L + 101L;

        var result = new List<(int Tag, long Value)>(baseRow.Length + 2);
        var hasTag1 = false;
        var hasTag2 = false;
        foreach (var (tag, value) in baseRow)
        {
            if (tag == 1)
            {
                hasTag1 = true;
                result.Add((1, rowId));
            }
            else if (tag == 2)
            {
                hasTag2 = true;
                result.Add((2, attrId));
            }
            else
            {
                result.Add((tag, value));
            }
        }

        if (!hasTag2) result.Insert(0, (2, attrId));
        if (!hasTag1) result.Insert(0, (1, rowId));

        return result.ToArray();
    }

    private (int Tag, long Value)[] PickArchetype(uint attrId)
    {
        _battleAttrs.TryGetValue(attrId, out var meta);
        var inherentId = meta is { InherentAttributeId: > 0 } ? meta.InherentAttributeId : attrId;
        var hasInh = _inherent.TryGetValue(inherentId, out var info)
            || (inherentId != attrId && _inherent.TryGetValue(attrId, out info));

        if (meta is not null && !string.IsNullOrEmpty(meta.MonsterType))
        {
            var mtype = meta.MonsterType;
            if (mtype.Equals("Boss", StringComparison.OrdinalIgnoreCase)
                || mtype.Equals("TBoss", StringComparison.OrdinalIgnoreCase)
                || mtype.StartsWith("Ashley", StringComparison.OrdinalIgnoreCase))
            {
                return _archetypes["boss"];
            }
            if (mtype.Equals("SBoss", StringComparison.OrdinalIgnoreCase))
                return _archetypes.TryGetValue("sboss", out var sb) ? sb : _archetypes["boss"];
            if (mtype.Equals("Elite", StringComparison.OrdinalIgnoreCase))
                return _archetypes.TryGetValue("heavy", out var hv) ? hv : _archetypes["standard"];
        }

        if (hasInh && info is not null)
        {
            if (info.IsBoss)
            {
                if (!info.IsHeavy && _archetypes.TryGetValue("sboss", out var sb2))
                    return sb2;
                return _archetypes["boss"];
            }
            if (info.IsHeavy || info.StunPursuit >= 100000 || info.DeadPursuit >= 100000 || info.DefHeaviness >= 150)
            {
                if (_archetypes.TryGetValue("heavy", out var heavy))
                    return heavy;
            }
            if (info.StunPursuit >= 40000 || info.DeadPursuit >= 40000)
            {
                if (_archetypes.TryGetValue("medium", out var medium))
                    return medium;
            }
        }

        return _archetypes["standard"];
    }

    private void LoadBattleMonsters(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
            return;

        foreach (var prop in attrs.EnumerateObject())
        {
            if (!uint.TryParse(prop.Name, out var attrId) || prop.Value.ValueKind != JsonValueKind.Object)
                continue;
            var el = prop.Value;
            var monsterType = el.TryGetProperty("monsterType", out var mt) && mt.ValueKind == JsonValueKind.String
                ? mt.GetString() ?? ""
                : "";
            var inhId = el.TryGetProperty("inherentAttributeId", out var inh) && inh.TryGetUInt32(out var iv) ? iv : 0u;
            var lvId = el.TryGetProperty("monsterLevelId", out var lv) && lv.TryGetUInt32(out var lvv) ? lvv : 0u;
            var hbType = el.TryGetProperty("healthBarType", out var hb) && hb.TryGetInt32(out var hbv) ? hbv : 0;
            _battleAttrs[attrId] = new BattleMonsterAttrMeta(monsterType, inhId, lvId, hbType);
        }
    }

    private void LoadInherentAttributes(ITableManager tables)
    {
        if (!tables.TryGet("C_MonsterInherentAttributeTable", out var table)) return;
        foreach (var row in table.Rows)
        {
            var id = ReadUInt32(row, "ID");
            if (id == 0) continue;
            var isBoss = ReadUInt32(row, "Is_Boss") != 0;
            var isHeavy = ReadUInt32(row, "Is_Heavy") != 0;
            var heaviness = ReadInt32(row, "DEF_Heaviness");
            var stunPursuit = ReadUInt32(row, "EnterStunRegainPursuitValue");
            var deadPursuit = ReadUInt32(row, "DeadlyRegainPursuitValue");
            _inherent[id] = new MonsterInherentInfo(isBoss, isHeavy, heaviness, stunPursuit, deadPursuit);
        }
    }

    private static uint ReadUInt32(TableRow row, string col) =>
        row.TryGet<uint>(col, out var u) ? u :
        row.TryGet<int>(col, out var i) && i >= 0 ? (uint)i :
        row.TryGet<ulong>(col, out var ul) && ul <= uint.MaxValue ? (uint)ul : 0u;

    private static int ReadInt32(TableRow row, string col) =>
        row.TryGet<int>(col, out var i) ? i :
        row.TryGet<uint>(col, out var u) && u <= int.MaxValue ? (int)u : 0;
}
