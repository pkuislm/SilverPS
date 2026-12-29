using SilverPalace.Resource;
using Pb.Resource;

internal static class TableChecks
{
    public static async Task Run(string snapshotDirectory)
    {
        const string items = TableNames.Items;
        const string missing = "P_MissingTable_PalaceChecks";
        var catalog = ResourceCatalog.Load(snapshotDirectory, new[] { items, items.ToLowerInvariant() });
        ITableManager tables = catalog.Tables;
        Check(tables.PreloadNames.SequenceEqual(new[] { items }) &&
            tables.LoadedNames.SequenceEqual(tables.PreloadNames), "Unexpected preloaded tables");
        Check(!tables.TryGet(missing, out var absent) && absent is null, "Missing table returned a value");
        Throws<KeyNotFoundException>(() => tables.Get(missing));
        Throws<InvalidDataException>(() => ResourceCatalog.Load(snapshotDirectory, new[] { missing }));

        var item = tables.Get<P_ItemTable>(60200001);
        var typedRows = tables.Rows<P_ItemTable>();
        Check(typedRows.Count == tables.Rows(items).Count && typedRows.Single(i => i.ID == item.ID).Equals(item),
            "Generated and dynamic item views disagree");
        Check(tables.Get<P_ItemTable>(1) is { HasLimitDiscard: true, LimitDiscard: 0 } &&
            !tables.Get<P_ItemTable>(72100001).HasLimitDiscard &&
            !tables.RequireRow(items, 72100001).Has("LimitDiscard"), "Optional presence was lost");
        Check(!tables.TryGet<P_ItemTable>(uint.MaxValue, out var missingItem) && missingItem is null,
            "Unknown typed ID returned an item");
        Throws<KeyNotFoundException>(() => tables.Get<P_ItemTable>(uint.MaxValue));
        Throws<ArgumentException>(() => tables.Rows<P_ItemTable_ARRAY>());
        var edited = tables.Get<P_ItemTable>(item.ID);
        edited.Param.Clear();
        edited.HoldLimit = 0;
        var fromList = typedRows[0];
        fromList.ID = uint.MaxValue;
        Check(typedRows[0].ID != uint.MaxValue && tables.Get<P_ItemTable>(item.ID).Equals(item),
            "Editing generated rows mutated cached data");
        Check(tables.GetValue<uint>(items, 1, "holdlimit") == 99999999 &&
            tables.TryGetValue(items, 1, "Rare", out int rarity) && rarity == 3, "Direct field lookup failed");
        Check(!tables.TryGetValue<uint>(missing, 1, "ID", out _) &&
            !tables.TryGetValue<uint>(items, uint.MaxValue, "ID", out _) &&
            !tables.TryGetValue<uint>(items, 1, "NoSuchField", out _) &&
            !tables.TryGetValue<uint>(items, 1, "Rare", out _), "Unexpected value for absent or mistyped field");
        Throws<KeyNotFoundException>(() => tables.RequireRow(items, uint.MaxValue));
        Throws<InvalidCastException>(() => tables.GetValue<uint>(items, 1, "Rare"));
        var row = tables.Row(items, item.ID) ?? throw new InvalidDataException("Item lookup missed an existing ID");
        Check(row.Get<uint>("ID") == item.ID && row.Get<uint>("HoldLimit") == item.HoldLimit,
            "Indexed item differs from the catalog");
        Check(item.Param.Count >= 5 && item.Param.Distinct().Count() < item.Param.Count &&
            row.GetList<uint>("Param").SequenceEqual(item.Param),
            "Repeated item parameters lost their order or duplicates");
        Check(tables.Row(items, (decimal)uint.MaxValue + 1) is null, "Unknown item ID returned a row");
        Throws<InvalidDataException>(() => tables.Row(items, item.Rare, "Rare"));
        Check(tables.Row(items, item.ID)?.Get<uint>("ID") == item.ID, "Failed index broke ID lookup");

        const string maps = TableNames.Maps;
        var table = await LoadConcurrently(tables, maps);
        Check(table.Name == maps && table.Path.EndsWith("p_mapdatatable.data", StringComparison.OrdinalIgnoreCase),
            "Map table metadata was lost");
        Check(tables.LoadedNames.Count == 2 && tables.LoadedNames.Contains(maps) && tables.IsLoaded(maps) &&
            tables.PreloadNames.SequenceEqual(new[] { items }), "Unexpected lazy load set");
        const ulong mapId = 101000000000;
        var generatedMap = tables.Get<P_MapDataTable>(mapId);
        Check(generatedMap.ID == mapId, "Generated map ID was truncated");
        generatedMap.DefaultPos.Items.Clear();
        var map = tables.Row(maps, mapId) ?? throw new InvalidDataException("Map lookup missed a 64-bit ID");
        Check(map.Get<ulong>("ID") == mapId && map.GetText("LevelPath").StartsWith("/Game/Maps/",
            StringComparison.Ordinal), "Map ID or bytes decoded incorrectly");
        Check(map.GetTextList("DefaultPos").SequenceEqual(new[] { "FVector", "-43080", "39860", "827" }),
            "Nested map coordinates decoded incorrectly");

        var empty = tables.Get("P_BattleLevelTable");
        Check(empty.Rows.Count == 0 && tables.Rows<P_BattleLevelTable>().Count == 0 &&
            empty.Columns.Any(c => c.Name == "ID") && tables.Row(empty.Name, 1) is null,
            "An empty table must retain its schema and return no rows");
        var client = tables.Get("C_ItemUITable");
        Check(client.Rows.Count > 0 && client.Rows.Any(r => r.TryGet<ulong>("Name", out _)),
            "Dynamic client table lookup failed");
        foreach (var language in new[] { "c_ja", "c_ko" })
        {
            var main = tables.Get(language);
            var extra = tables.Get(language + "_");
            Check(main.Name != extra.Name && main.Path != extra.Path && main.Schema == extra.Schema &&
                main.Rows.Count > extra.Rows.Count && extra.Rows.Count > 0 &&
                extra.Rows[0].Has("TransInfo"), $"Language alias {language}_ did not resolve independently");
        }
    }

    private static async Task<ResourceTable> LoadConcurrently(ITableManager tables, string name)
    {
        Check(!tables.LoadedNames.Contains(name, StringComparer.OrdinalIgnoreCase), $"{name} loaded too early");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 16).Select(async i =>
        {
            await start.Task;
            if (i % 3 == 0) _ = tables.Get<P_MapDataTable>(101000000000);
            return tables.Get(i % 2 == 0 ? name : name.ToLowerInvariant());
        }).ToArray();
        start.SetResult();
        var loaded = await Task.WhenAll(requests);
        Check(loaded.All(table => ReferenceEquals(loaded[0], table)), $"Concurrent reads did not share {name}");
        Check(tables.TryGet(name, out var cached) && ReferenceEquals(cached, loaded[0]),
            $"Cache did not retain {name}");
        return loaded[0];
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
