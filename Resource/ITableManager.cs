using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;

namespace SilverPalace.Resource;

/// <summary>One read-only resource snapshot. Inject this interface into gameplay services.</summary>
public interface ITableManager
{
    string? SnapshotDirectory => null;
    IReadOnlyList<string> PreloadNames { get; }
    IReadOnlyList<string> LoadedNames { get; }
    bool IsLoaded(string name);
    /// <summary>Returns a detached copy of a generated Pb.Resource row.</summary>
    T Get<T>(decimal id, string keyField = "ID") where T : class, IMessage<T>;
    bool TryGet<T>(decimal id, [NotNullWhen(true)] out T? row, string keyField = "ID") where T : class, IMessage<T>;
    /// <summary>Each element access clones that row. Count does not clone any rows.</summary>
    IReadOnlyList<T> Rows<T>() where T : class, IMessage<T>;
    ResourceTable Get(string name);
    bool TryGet(string name, [NotNullWhen(true)] out ResourceTable? table);
    IReadOnlyList<TableColumn> Columns(string name);
    IReadOnlyList<TableRow> Rows(string name);
    TableRow? Row(string name, decimal id, string keyField = "ID");
}

public static class TableAccess
{
    public static TableRow RequireRow(this ITableManager tables, string name, decimal id, string keyField = "ID") =>
        tables.Row(name, id, keyField)
        ?? throw new KeyNotFoundException($"No row in {name} with {keyField}={id}.");

    public static T GetValue<T>(this ITableManager tables, string name, decimal id, string field,
        string keyField = "ID") => tables.RequireRow(name, id, keyField).Get<T>(field);

    /// <summary>Missing tables, rows, fields or mismatched value types return false. Invalid data still throws.</summary>
    public static bool TryGetValue<T>(this ITableManager tables, string name, decimal id, string field,
        [MaybeNullWhen(false)] out T value, string keyField = "ID")
    {
        if (tables.TryGet(name, out var table) && table.Row(id, keyField) is { } row)
            return row.TryGet(field, out value);
        value = default;
        return false;
    }
}

public static class TableNames
{
    public const string Items = "P_ItemTable";
    public const string Characters = "P_CharacterTable";
    public const string PlayerDefaults = "S_PlayerIniTable";
    public const string TeamLevels = "P_TeamLevelTable";
    public const string WorldLevels = "P_WorldLevelTable";
    public const string Maps = "P_MapDataTable";
}
