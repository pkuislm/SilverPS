using System.Text;
using System.Text.RegularExpressions;
using Pb.Resource;
using SilverPalace.Network;
using SilverPalace.Resource;

namespace SilverPalace.Admin;

public sealed record AdminItemEntry(
    uint Id,
    string Name,
    string Desc,
    int Rare,
    uint HoldLimit,
    uint ShowType,
    int UseType);

public sealed record AdminCharacterEntry(
    uint Id,
    string Name,
    string Title,
    int RareType,
    int ElementType,
    int GenderType);

public sealed record AdminProtocolEntry(
    int Id,
    string Name,
    string Type,
    string Channel,
    int? Pair);

public sealed record AdminLookupColumn(string Name, string Type, bool Repeated);

public sealed record AdminLookupResult(
    string Table,
    int TotalRows,
    bool Truncated,
    AdminLookupColumn[] Columns,
    Dictionary<string, object?>[] Rows);

public sealed class AdminCatalog
{
    private static readonly string[] DefaultBrowseTables =
    [
        "P_ItemTable",
        "C_ItemUITable",
        "P_CharacterTable",
        "C_CharacterClientTable",
        "P_TeamLevelTable",
        "P_WorldLevelTable",
        "P_MapDataTable",
        "S_PlayerIniTable",
        "P_MoneyTable",
        "P_HeadIconTable",
        "P_CharacterSkinTable",
        "P_BreakTemplateTable",
        "P_BreakLimitTable",
        "P_LevelUpCostTable",
        "P_LevelUpTemplateTable",
        "P_CharacterConstConfig",
        "P_TalentNodeTable",
        "P_ConstellationTable",
        "P_InsideAttributeTable",
        "c_zh",
        "c_task_zh"
    ];

    private static readonly HashSet<string> TextHintColumnNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Name", "Title", "Desc", "Text", "NameWithJob", "BackgroundDesc"
    };

    private readonly ITableManager _tables;
    private readonly ResourceCatalog _catalog;
    private readonly object _gate = new();

    private Dictionary<ulong, string>? _zh;
    private Dictionary<ulong, string>? _taskZh;
    private readonly Lazy<Dictionary<uint, string>> _textMasks;
    private AdminItemEntry[]? _items;
    private Dictionary<uint, AdminItemEntry>? _itemMap;
    private AdminCharacterEntry[]? _characters;
    private Dictionary<uint, AdminCharacterEntry>? _characterMap;
    private AdminProtocolEntry[]? _protocols;

    public AdminCatalog(ITableManager tables, ResourceCatalog catalog)
    {
        _tables = tables;
        _catalog = catalog;
        _textMasks = new(() => tables.TryGet("P_TextMaskTable", out _)
            ? tables.Rows<P_TextMaskTable>().ToDictionary(m => m.ID, m => GetLocalizedText(m.AfterUnmaskIndex))
            : []);
    }

    public IReadOnlyDictionary<uint, string> TextMasks => _textMasks.Value;

    public IReadOnlyDictionary<ulong, string> ZhTexts
    {
        get
        {
            EnsureLocalizationLoaded();
            return _zh!;
        }
    }

    public IReadOnlyDictionary<ulong, string> TaskZhTexts
    {
        get
        {
            EnsureLocalizationLoaded();
            return _taskZh!;
        }
    }

    public string GetLocalizedText(ulong textId)
    {
        if (textId == 0) return "";
        EnsureLocalizationLoaded();
        if (_zh!.TryGetValue(textId, out var zh)) return zh;
        if (_taskZh!.TryGetValue(textId, out var taskZh)) return taskZh;
        return "";
    }

    public AdminItemEntry[] Items
    {
        get
        {
            EnsureItemsLoaded();
            return _items!;
        }
    }

    public AdminCharacterEntry[] Characters
    {
        get
        {
            EnsureCharactersLoaded();
            return _characters!;
        }
    }

    public bool TryGetItem(uint itemId, out AdminItemEntry? item)
    {
        EnsureItemsLoaded();
        return _itemMap!.TryGetValue(itemId, out item);
    }

    public string GetItemName(uint itemId)
    {
        EnsureItemsLoaded();
        if (_itemMap!.TryGetValue(itemId, out var item) && !string.IsNullOrWhiteSpace(item.Name))
            return RevealText(item.Name);
        return $"#{itemId}";
    }

    public string GetCharacterName(uint charId)
    {
        EnsureCharactersLoaded();
        if (_characterMap!.TryGetValue(charId, out var ch) && !string.IsNullOrWhiteSpace(ch.Name))
            return RevealText(ch.Name);
        return FallbackCharacterName(charId) ?? $"#{charId}";
    }

    public AdminItemEntry[] SearchItems(string? q, int limit = 100)
    {
        EnsureItemsLoaded();
        var clamped = Math.Clamp(limit, 1, 500);
        var query = q?.Trim();
        if (string.IsNullOrEmpty(query))
            return _items!.Take(clamped).ToArray();

        var hasExactId = uint.TryParse(query, out var exactId);
        var results = new List<AdminItemEntry>(clamped);
        if (hasExactId && _itemMap!.TryGetValue(exactId, out var exact))
            results.Add(exact);

        foreach (var item in _items!)
        {
            if (results.Count >= clamped) break;
            if (hasExactId && item.Id == exactId) continue;

            if (item.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                RevealText(item.Name).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                RevealText(item.Desc).Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(item);
            }
        }
        return results.ToArray();
    }

    public AdminProtocolEntry[] SearchProtocols(string? q, int limit = 200)
    {
        EnsureProtocolsLoaded();
        var clamped = Math.Clamp(limit, 1, 1000);
        var query = q?.Trim();
        if (string.IsNullOrEmpty(query))
            return _protocols!.Take(clamped).ToArray();

        var hasExactId = int.TryParse(query, out var exactId);
        var results = new List<AdminProtocolEntry>(clamped);
        foreach (var p in _protocols!)
        {
            if (results.Count >= clamped) break;
            if ((hasExactId && p.Id == exactId) ||
                p.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Type.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Channel.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(p);
            }
        }
        return results.ToArray();
    }

    public string[] ListTables()
    {
        var set = new HashSet<string>(DefaultBrowseTables, StringComparer.OrdinalIgnoreCase);
        foreach (var loaded in _tables.LoadedNames)
            set.Add(loaded);
        foreach (var preloaded in _tables.PreloadNames)
            set.Add(preloaded);
        return set.OrderBy(static n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public AdminLookupResult BrowseTable(string name, string? q, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Table name is required.");
        if (!_tables.TryGet(name.Trim(), out var table))
            throw new KeyNotFoundException($"Table '{name}' not found.");

        EnsureLocalizationLoaded();
        var clamped = Math.Clamp(limit, 1, 500);
        var query = q?.Trim();
        var columns = table.Columns
            .Select(static c => new AdminLookupColumn(c.Name, c.Type, c.Repeated))
            .ToArray();

        var matched = new List<Dictionary<string, object?>>(Math.Min(clamped, table.Rows.Count));
        var truncated = false;

        foreach (var row in table.Rows)
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var hit = string.IsNullOrEmpty(query);

            foreach (var col in table.Columns)
            {
                if (!row.Values.TryGetValue(col.Name, out var raw))
                    continue;

                var converted = ConvertCellValue(col.Name, raw);
                dict[col.Name] = converted;

                if (!hit && converted is not null && MatchesQuery(converted, query!))
                    hit = true;
            }

            if (!hit) continue;

            if (matched.Count >= clamped)
            {
                truncated = true;
                break;
            }
            matched.Add(dict);
        }

        return new AdminLookupResult(
            table.Name,
            table.Rows.Count,
            truncated,
            columns,
            matched.ToArray());
    }

    private void EnsureLocalizationLoaded()
    {
        if (_zh is not null && _taskZh is not null) return;
        lock (_gate)
        {
            if (_zh is null)
                _zh = LoadTextDictionary("c_zh");
            if (_taskZh is null)
                _taskZh = LoadTextDictionary("c_task_zh");
        }
    }

    private Dictionary<ulong, string> LoadTextDictionary(string tableName)
    {
        var map = new Dictionary<ulong, string>();
        try
        {
            if (!_tables.TryGet(tableName, out var table))
                return map;

            foreach (var row in table.Rows)
            {
                if (!TryReadUInt64(row, "ID", out var id) || id == 0)
                    continue;
                var text = TryReadText(row, "TransInfo");
                if (!string.IsNullOrEmpty(text))
                    map[id] = text;
            }
        }
        catch
        {
            // Keep partial/empty dictionary if a client text table is missing or unreadable.
        }
        return map;
    }

    private void EnsureItemsLoaded()
    {
        if (_items is not null && _itemMap is not null) return;
        EnsureLocalizationLoaded();
        lock (_gate)
        {
            if (_items is not null && _itemMap is not null) return;

            var uiNames = new Dictionary<uint, (string Name, string Desc)>();
            try
            {
                if (_tables.TryGet("C_ItemUITable", out var uiTable))
                {
                    foreach (var row in uiTable.Rows)
                    {
                        if (!TryReadUInt32(row, "ID", out var id) || id == 0)
                            continue;
                        var name = TryReadUInt64(row, "Name", out var nameId) ? ResolveTextUnlocked(nameId) : "";
                        var desc = TryReadUInt64(row, "Desc", out var descId) ? ResolveTextUnlocked(descId) : "";
                        uiNames[id] = (name, desc);
                    }
                }
            }
            catch
            {
                // UI table is optional.
            }

            var list = new List<AdminItemEntry>();
            var map = new Dictionary<uint, AdminItemEntry>();
            try
            {
                if (_tables.TryGet(TableNames.Items, out var itemTable))
                {
                    foreach (var row in itemTable.Rows)
                    {
                        if (!TryReadUInt32(row, "ID", out var id) || id == 0)
                            continue;
                        TryReadInt32(row, "Rare", out var rare);
                        TryReadUInt32(row, "HoldLimit", out var holdLimit);
                        TryReadUInt32(row, "ShowType", out var showType);
                        TryReadInt32(row, "UseType", out var useType);
                        uiNames.TryGetValue(id, out var ui);

                        var entry = new AdminItemEntry(
                            id,
                            ui.Name ?? "",
                            ui.Desc ?? "",
                            rare,
                            holdLimit,
                            showType,
                            useType);
                        list.Add(entry);
                        map[id] = entry;
                    }
                }
            }
            catch
            {
                // Keep empty list if table cannot be read.
            }

            list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            _items = list.ToArray();
            _itemMap = map;
        }
    }

    private void EnsureCharactersLoaded()
    {
        if (_characters is not null && _characterMap is not null) return;
        EnsureLocalizationLoaded();
        lock (_gate)
        {
            if (_characters is not null && _characterMap is not null) return;

            var uiMap = new Dictionary<uint, (string Name, string Title)>();
            try
            {
                if (_tables.TryGet("C_CharacterClientTable", out var uiTable))
                {
                    foreach (var row in uiTable.Rows)
                    {
                        if (!TryReadUInt32(row, "ID", out var id) || id == 0)
                            continue;
                        var name = TryReadUInt64(row, "Name", out var nameId) ? ResolveTextUnlocked(nameId) : "";
                        var title = TryReadUInt64(row, "Title", out var titleId) ? ResolveTextUnlocked(titleId) : "";
                        uiMap[id] = (name, title);
                    }
                }
            }
            catch
            {
                // Client table is optional.
            }

            var list = new List<AdminCharacterEntry>();
            var map = new Dictionary<uint, AdminCharacterEntry>();
            try
            {
                if (_tables.TryGet(TableNames.Characters, out var charTable))
                {
                    foreach (var row in charTable.Rows)
                    {
                        if (!TryReadUInt32(row, "ID", out var id) || id == 0)
                            continue;
                        TryReadInt32(row, "Rare_Type", out var rareType);
                        TryReadInt32(row, "Element_Type", out var elementType);
                        TryReadInt32(row, "Gender_Type", out var genderType);
                        uiMap.TryGetValue(id, out var ui);

                        var name = !string.IsNullOrWhiteSpace(ui.Name)
                            ? ui.Name
                            : (FallbackCharacterName(id) ?? "");
                        var entry = new AdminCharacterEntry(
                            id,
                            name,
                            ui.Title ?? "",
                            rareType,
                            elementType,
                            genderType);
                        list.Add(entry);
                        map[id] = entry;
                    }
                }
            }
            catch
            {
                // Keep empty list if table cannot be read.
            }

            list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            _characters = list.ToArray();
            _characterMap = map;
        }
    }

    private void EnsureProtocolsLoaded()
    {
        if (_protocols is not null) return;
        lock (_gate)
        {
            if (_protocols is not null) return;
            _protocols = _catalog.Commands.Values
                .OrderBy(static c => c.Id)
                .Select(static c => new AdminProtocolEntry(c.Id, c.Name, c.Type, c.Channel, c.Pair))
                .ToArray();
        }
    }

    private string ResolveTextUnlocked(ulong textId)
    {
        if (textId == 0) return "";
        if (_zh is not null && _zh.TryGetValue(textId, out var zh)) return zh;
        if (_taskZh is not null && _taskZh.TryGetValue(textId, out var taskZh)) return taskZh;
        return "";
    }

    // Keep markers for the web UI. Search and plain-text commands need the revealed name.
    private string RevealText(string text)
    {
        if (!text.Contains("<TextMask", StringComparison.Ordinal)) return text;
        return Regex.Replace(text, """<TextMask MaskID="(\d+)">""", match =>
            uint.TryParse(match.Groups[1].Value, out var id) && TextMasks.TryGetValue(id, out var name)
                && !string.IsNullOrWhiteSpace(name) ? name : "？？？");
    }

    private object? ConvertCellValue(string columnName, object raw)
    {
        switch (raw)
        {
            case ulong u64:
                if (TextHintColumnNames.Contains(columnName))
                {
                    var text = ResolveTextUnlocked(u64);
                    if (!string.IsNullOrEmpty(text))
                        return $"{u64} ({text})";
                }
                return u64;

            case uint u32:
                if (TextHintColumnNames.Contains(columnName))
                {
                    var text = ResolveTextUnlocked(u32);
                    if (!string.IsNullOrEmpty(text))
                        return $"{u32} ({text})";
                }
                return u32;

            case ReadOnlyMemory<byte> bytes:
                return DecodeSafeUtf8(bytes.Span);

            case string s:
                return s;

            case bool or int or long or float or double:
                return raw;

            case IReadOnlyList<ReadOnlyMemory<byte>> byteList:
                return byteList.Select(static b => DecodeSafeUtf8(b.Span)).ToArray();

            case IReadOnlyList<IReadOnlyList<ReadOnlyMemory<byte>>> nestedByteList:
                return nestedByteList.Select(static group => group.Select(static b => DecodeSafeUtf8(b.Span)).ToArray()).ToArray();

            case IReadOnlyList<uint> u32List:
                return u32List.ToArray();

            case IReadOnlyList<int> i32List:
                return i32List.ToArray();

            case IReadOnlyList<ulong> u64List:
                return u64List.ToArray();

            case IReadOnlyList<long> i64List:
                return i64List.ToArray();

            case IReadOnlyList<float> f32List:
                return f32List.ToArray();

            case IReadOnlyList<double> f64List:
                return f64List.ToArray();

            case IReadOnlyList<bool> boolList:
                return boolList.ToArray();

            case IReadOnlyList<string> strList:
                return strList.ToArray();

            default:
                return raw.ToString();
        }
    }

    private static string DecodeSafeUtf8(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty) return "";
        try
        {
            var s = Encoding.UTF8.GetString(span);
            return s.Length > 500 ? s[..500] + "…" : s;
        }
        catch
        {
            return Convert.ToHexString(span[..Math.Min(span.Length, 64)]);
        }
    }

    private static bool MatchesQuery(object value, string query)
    {
        if (value is string s)
            return s.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (value is Array arr)
        {
            foreach (var item in arr)
            {
                if (item is not null && MatchesQuery(item, query))
                    return true;
            }
            return false;
        }
        return value.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool TryReadUInt32(TableRow row, string field, out uint value)
    {
        if (row.TryGet<uint>(field, out value)) return true;
        if (row.TryGet<int>(field, out var i32) && i32 >= 0) { value = (uint)i32; return true; }
        if (row.TryGet<ulong>(field, out var u64) && u64 <= uint.MaxValue) { value = (uint)u64; return true; }
        if (row.TryGet<long>(field, out var i64) && i64 >= 0 && i64 <= uint.MaxValue) { value = (uint)i64; return true; }
        value = 0;
        return false;
    }

    private static bool TryReadUInt64(TableRow row, string field, out ulong value)
    {
        if (row.TryGet<ulong>(field, out value)) return true;
        if (row.TryGet<uint>(field, out var u32)) { value = u32; return true; }
        if (row.TryGet<long>(field, out var i64) && i64 >= 0) { value = (ulong)i64; return true; }
        if (row.TryGet<int>(field, out var i32) && i32 >= 0) { value = (ulong)i32; return true; }
        value = 0;
        return false;
    }

    private static bool TryReadInt32(TableRow row, string field, out int value)
    {
        if (row.TryGet<int>(field, out value)) return true;
        if (row.TryGet<uint>(field, out var u32) && u32 <= int.MaxValue) { value = (int)u32; return true; }
        value = 0;
        return false;
    }

    private static string TryReadText(TableRow row, string field)
    {
        if (row.TryGet<string>(field, out var s)) return s;
        if (row.TryGet<ReadOnlyMemory<byte>>(field, out var bytes)) return Encoding.UTF8.GetString(bytes.Span);
        return "";
    }

    private static string? FallbackCharacterName(uint charId) => charId switch
    {
        1001 => "女侦探",
        1002 => "男侦探",
        _ => null
    };
}
