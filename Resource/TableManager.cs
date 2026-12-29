using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Google.Protobuf;

namespace SilverPalace.Resource;

/// <summary>One cache per snapshot. A cold lookup reads only the indexed slice of Tables.bin.</summary>
public sealed class TableManager : ITableManager
{
    private sealed record Entry(string Name, string SchemaName, string Path, long Offset, int Size, int Rows, string Hash);
    private readonly string _dataFile;
    private readonly Dictionary<string, Entry> _entries;
    private readonly ConcurrentDictionary<string, Lazy<ResourceTable>> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    internal TableManager(string directory, JsonElement snapshot, int count, IEnumerable<string> preload)
    {
        SnapshotDirectory = directory;
        _dataFile = Path.Combine(directory, "Tables.bin");
        var size = new FileInfo(_dataFile).Length;
        if (size != snapshot.GetProperty("tables_bytes").GetInt64())
            throw new InvalidDataException("Tables.bin length differs from Snapshot.json.");
        var bytes = File.ReadAllBytes(Path.Combine(directory, "Tables.json"));
        SnapshotChecks.VerifyHash(bytes, snapshot.Text("tables_index_sha256"), "Tables.json");
        _entries = ReadIndex(bytes, count, size);
        var loaded = new List<string>();
        foreach (var name in preload.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Empty name in Tables:Preload.");
            try { loaded.Add(Get(name).Name); }
            catch (Exception ex) when (ex is KeyNotFoundException or IOException or InvalidDataException)
            {
                throw new InvalidDataException($"Cannot preload '{name}': {ex.Message}", ex);
            }
        }
        PreloadNames = loaded.AsReadOnly();
    }

    private static Dictionary<string, Entry> ReadIndex(byte[] bytes, int count, long size)
    {
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.GetArrayLength() != count)
            throw new InvalidDataException("Table count differs from Snapshot.json.");
        var entries = new Dictionary<string, Entry>(count, StringComparer.OrdinalIgnoreCase);
        long offset = 0;
        foreach (var row in json.RootElement.EnumerateArray())
        {
            var name = row.Text("name");
            var schemaName = row.TryGetProperty("schema_name", out _) ? row.Text("schema_name") : name;
            var entry = new Entry(name, schemaName, row.Text("path"), row.GetProperty("offset").GetInt64(),
                row.GetProperty("size").GetInt32(), row.GetProperty("rows").GetInt32(), row.Text("sha256"));
            if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Path) ||
                string.IsNullOrWhiteSpace(entry.SchemaName) ||
                entry.Offset != offset || entry.Size <= 0 || entry.Size > size - offset ||
                entry.Rows < 0 || entry.Rows > entry.Size / 2 || entry.Hash.Length != 64 ||
                !entry.Hash.All(Uri.IsHexDigit) || !entries.TryAdd(entry.Name, entry))
                throw new InvalidDataException($"Invalid or duplicate table index entry '{entry.Name}'.");
            offset += entry.Size;
        }
        if (offset != size) throw new InvalidDataException("Table index does not cover Tables.bin.");
        return entries;
    }

    public string? SnapshotDirectory { get; }
    public IReadOnlyList<string> PreloadNames { get; }
    public IReadOnlyList<string> LoadedNames => _cache.Values.Where(v => v.IsValueCreated)
        .Select(v => v.Value.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public bool IsLoaded(string name) => _cache.TryGetValue(name, out var entry) && entry.IsValueCreated;

    public T Get<T>(decimal id, string keyField = "ID") where T : class, IMessage<T> =>
        this.RequireRow(TableDecoder.NameOf<T>(), id, keyField).Copy<T>();

    public bool TryGet<T>(decimal id, [NotNullWhen(true)] out T? row, string keyField = "ID")
        where T : class, IMessage<T>
    {
        row = TryGet(TableDecoder.NameOf<T>(), out var table) ? table.Row(id, keyField)?.Copy<T>() : null;
        return row is not null;
    }

    public IReadOnlyList<T> Rows<T>() where T : class, IMessage<T> =>
        new GeneratedRows<T>(Rows(TableDecoder.NameOf<T>()));

    private sealed class GeneratedRows<T>(IReadOnlyList<TableRow> rows) : IReadOnlyList<T>
        where T : class, IMessage<T>
    {
        public int Count => rows.Count;
        public T this[int index] => rows[index].Copy<T>();
        public IEnumerator<T> GetEnumerator() => rows.Select(static row => row.Copy<T>()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public ResourceTable Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var entry = _cache.GetOrAdd(name, static (key, manager) =>
            new Lazy<ResourceTable>(() => manager.Read(key), LazyThreadSafetyMode.ExecutionAndPublication), this);
        try { return entry.Value; }
        catch
        {
            // Remove only this failed attempt. A different caller may already be retrying.
            ((ICollection<KeyValuePair<string, Lazy<ResourceTable>>>)_cache).Remove(new(name, entry));
            throw;
        }
    }

    public bool TryGet(string name, [NotNullWhen(true)] out ResourceTable? table)
    {
        try { table = Get(name); return true; }
        catch (KeyNotFoundException) { table = null; return false; }
    }

    public IReadOnlyList<TableColumn> Columns(string name) => Get(name).Columns;
    public IReadOnlyList<TableRow> Rows(string name) => Get(name).Rows;
    public TableRow? Row(string name, decimal id, string keyField = "ID") => Get(name).Row(id, keyField);

    private ResourceTable Read(string name)
    {
        if (!_entries.TryGetValue(name, out var entry))
            throw new KeyNotFoundException($"Table '{name}' was not found in this snapshot.");
        var data = new byte[entry.Size];
        using (var input = File.OpenRead(_dataFile))
        {
            input.Position = entry.Offset;
            input.ReadExactly(data);
        }
        SnapshotChecks.VerifyHash(data, entry.Hash, entry.Name);
        return TableDecoder.Decode(entry.Name, entry.SchemaName, entry.Path, data, entry.Rows);
    }
}
