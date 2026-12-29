using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Google.Protobuf;

namespace SilverPalace.Resource;

public sealed record TableColumn(string Name, int Number, string Type, bool Repeated);

public sealed class TableRow
{
    private readonly IMessage? _message;
    private readonly Lazy<IReadOnlyDictionary<string, object>>? _projection;
    private readonly IReadOnlyDictionary<string, object>? _values;

    public TableRow(IReadOnlyDictionary<string, object> values) => _values = values;

    // Generated messages stay private. Materialize the dynamic projection only when requested.
    public TableRow(IMessage message, Func<IMessage, IReadOnlyDictionary<string, object>> project)
    {
        _message = message;
        _projection = new(() => project(message));
    }

    public IReadOnlyDictionary<string, object> Values => _values ?? _projection!.Value;
    public T Copy<T>() where T : class, IMessage<T> => _message is T typed
        ? typed.Clone() : throw new InvalidCastException($"Row has no generated {typeof(T).Name} message.");

    internal object? Key(TableColumn column)
    {
        if (_message is null) return Values.GetValueOrDefault(column.Name);
        var accessor = _message.Descriptor.FindFieldByNumber(column.Number).Accessor;
        return accessor.HasValue(_message) ? accessor.GetValue(_message) : null;
    }

    public bool Has(string field) => Values.ContainsKey(field);

    public T Get<T>(string field)
    {
        if (!Values.TryGetValue(field, out var value)) throw new KeyNotFoundException($"Missing field '{field}'.");
        return value is T typed ? typed : throw new InvalidCastException(
            $"Field '{field}' is {value.GetType().Name}, requested {typeof(T).Name}.");
    }

    public bool TryGet<T>(string field, [MaybeNullWhen(false)] out T result)
    {
        if (Values.TryGetValue(field, out var value) && value is T typed)
        {
            result = typed;
            return true;
        }
        result = default;
        return false;
    }

    public T GetOrDefault<T>(string field, T fallback) => Has(field) ? Get<T>(field) : fallback;
    public IReadOnlyList<T> GetList<T>(string field) =>
        Has(field) ? Get<IReadOnlyList<T>>(field) : Array.Empty<T>();

    // Bytes are kept intact unless the caller explicitly requests UTF-8.
    public string GetText(string field) => TryGet<string>(field, out var text)
        ? text : Encoding.UTF8.GetString(Get<ReadOnlyMemory<byte>>(field).Span);

    public IReadOnlyList<string> GetTextList(string field) =>
        TryGet<IReadOnlyList<string>>(field, out var texts) ? texts :
        GetList<ReadOnlyMemory<byte>>(field).Select(static bytes => Encoding.UTF8.GetString(bytes.Span)).ToArray();
}

public sealed class ResourceTable
{
    private readonly ConcurrentDictionary<string, Lazy<FrozenDictionary<decimal, TableRow>>> _indexes =
        new(StringComparer.OrdinalIgnoreCase);
    public string Name { get; }
    public string Path { get; }
    public string Schema { get; }
    public IReadOnlyList<TableColumn> Columns { get; }
    public IReadOnlyList<TableRow> Rows { get; }

    public ResourceTable(string name, string path, string schema, TableColumn[] columns, TableRow[] rows)
    {
        Name = name;
        Path = path;
        Schema = schema;
        Columns = Array.AsReadOnly(columns);
        Rows = Array.AsReadOnly(rows);
    }

    // decimal represents every signed/unsigned 64-bit integer exactly.
    public TableRow? Row(decimal id, string keyField = "ID")
    {
        if (!_indexes.TryGetValue(keyField, out var index))
        {
            var column = Columns.FirstOrDefault(c => string.Equals(c.Name, keyField, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException($"Missing index column {Name}.{keyField}.");
            if (column.Repeated || column.Type is not ("int32" or "int64" or "uint32" or "uint64"))
                throw new InvalidDataException($"{Name}.{column.Name} must be a scalar integer key.");
            index = _indexes.GetOrAdd(column.Name, _ => new(() => BuildIndex(column)));
        }
        return index.Value.GetValueOrDefault(id);
    }

    private FrozenDictionary<decimal, TableRow> BuildIndex(TableColumn column)
    {
        var index = new Dictionary<decimal, TableRow>(Rows.Count);
        foreach (var row in Rows)
        {
            var value = row.Key(column) ?? throw new InvalidDataException($"Missing key in {Name}.{column.Name}.");
            var number = Convert.ToDecimal(value);
            if (!index.TryAdd(number, row))
                throw new InvalidDataException($"Duplicate key {number} in {Name}.{column.Name}.");
        }
        return index.ToFrozenDictionary();
    }
}
