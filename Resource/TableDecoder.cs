using System.Collections;
using System.Collections.ObjectModel;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Pb.Resource;

namespace SilverPalace.Resource;

internal static class TableDecoder
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private delegate void ReadField(CodedInputStream input, long end, uint wire, Dictionary<string, object> values);

    private static readonly Dictionary<string, MessageDescriptor> Arrays = ResourceEnvelope.Descriptor.File.MessageTypes
        .Where(m => m.Name.EndsWith("_ARRAY", StringComparison.Ordinal))
        .ToDictionary(m => m.Name[..^6], StringComparer.Ordinal);

    internal static string NameOf<T>() where T : class, IMessage<T>
    {
        var name = typeof(T).Name;
        if (!Arrays.TryGetValue(name, out var array) || array.FindFieldByNumber(1).MessageType.ClrType != typeof(T))
            throw new ArgumentException($"{typeof(T).FullName} is not a generated resource row.");
        return name;
    }

    internal static ResourceTable Decode(string name, string schemaName, string path, byte[] data, int count)
    {
        try
        {
            var envelope = ResourceEnvelope.Parser.ParseFrom(data);
            if (!envelope.HasSchemaText || !envelope.HasArrayPayload)
                throw new InvalidDataException("Missing schema or array payload.");
            var end = envelope.ArrayPayload.Length;
            if (count < 0 || count > end / 2)
                throw new InvalidDataException($"Invalid row count {count}.");

            var columns = new List<TableColumn>();
            var readers = new Dictionary<int, ReadField>();
            var metadata = new List<string>();
            // Client language files can share their embedded message name (c_ja.data and c_ja_.data).
            ParseSchema(schemaName, envelope.SchemaText, columns, readers, metadata);
            // C_POIFlag omits this metadata entirely.
            if (envelope.Columns.Count > 0 && !envelope.Columns.SequenceEqual(metadata))
                throw new InvalidDataException("StringList column metadata mismatch.");
            if (Arrays.TryGetValue(name, out var array))
                return DecodeGenerated(name, path, envelope, count, columns, array);
            if (name.StartsWith("P_", StringComparison.Ordinal) || name.StartsWith("S_", StringComparison.Ordinal))
                throw new InvalidDataException("Gameplay table has no generated parser.");

            using var input = envelope.ArrayPayload.CreateCodedInput();
            var rows = new TableRow[count];
            for (var i = 0; i < count; i++)
            {
                if (input.Position >= end || input.ReadTag() != 10)
                    throw new InvalidDataException($"Missing array item {i}.");
                var rowEnd = ReadEnd(input, end);
                var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                while (input.Position < rowEnd)
                {
                    var tag = input.ReadTag();
                    var number = (int)(tag >> 3);
                    if (!readers.TryGetValue(number, out var read))
                        throw new InvalidDataException($"Unknown field {number} in row {i}.");
                    read(input, rowEnd, tag & 7, values);
                }
                CheckEnd(input, rowEnd);
                rows[i] = new TableRow(new ReadOnlyDictionary<string, object>(values));
            }
            CheckEnd(input, end);

            return new ResourceTable(name, path, envelope.SchemaText, columns.ToArray(), rows);
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidDataException or DecoderFallbackException)
        {
            throw new InvalidDataException($"Invalid table {name} ({path}): {ex.Message}", ex);
        }
    }

    private static ResourceTable DecodeGenerated(string name, string path, ResourceEnvelope envelope,
        int count, List<TableColumn> columns, MessageDescriptor array)
    {
        var field = array.FindFieldByNumber(1);
        var fields = field.MessageType.Fields.InDeclarationOrder();
        if (fields.Count != columns.Count || !fields.Select(Column).SequenceEqual(columns))
            throw new InvalidDataException("Embedded schema differs from the generated type.");
        var message = array.Parser.ParseFrom(envelope.ArrayPayload);
        var items = (IList)field.Accessor.GetValue(message);
        if (items.Count != count) throw new InvalidDataException("Generated row count mismatch.");
        if (message is P_ItemTable_ARRAY itemTable) ItemTable.Validate(itemTable);
        var rows = new TableRow[count];
        for (var i = 0; i < count; i++) rows[i] = new TableRow((IMessage)items[i]!, Project);
        return new ResourceTable(name, path, envelope.SchemaText, columns.ToArray(), rows);
    }

    private static TableColumn Column(FieldDescriptor field)
    {
        var wrapper = field.FieldType == FieldType.Message;
        var type = wrapper ? (field.IsRepeated ? "bytes[]" : "bytes") : field.FieldType.ToString().ToLowerInvariant();
        return new TableColumn(field.Name, field.FieldNumber, type, field.IsRepeated || wrapper);
    }

    // Reflection here is for the optional dynamic view. Typed reads clone the parsed row directly.
    private static IReadOnlyDictionary<string, object> Project(IMessage message)
    {
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            if (!field.IsRepeated && !field.Accessor.HasValue(message)) continue;
            var value = field.Accessor.GetValue(message);
            if (field.IsRepeated && ((IList)value).Count == 0) continue;
            values.Add(field.Name, value switch
            {
                ByteString bytes => bytes.Memory,
                IMessage wrapper => StringList(wrapper),
                IEnumerable<IMessage> groups => Array.AsReadOnly(groups.Select(StringList).ToArray()),
                IEnumerable<ByteString> bytesList => Array.AsReadOnly(bytesList.Select(b => b.Memory).ToArray()),
                IList<uint> list => new ReadOnlyCollection<uint>(list),
                IList<int> list => new ReadOnlyCollection<int>(list),
                IList<ulong> list => new ReadOnlyCollection<ulong>(list),
                IList<long> list => new ReadOnlyCollection<long>(list),
                IList<float> list => new ReadOnlyCollection<float>(list),
                IList<double> list => new ReadOnlyCollection<double>(list),
                IList<bool> list => new ReadOnlyCollection<bool>(list),
                IList<string> list => new ReadOnlyCollection<string>(list),
                IList => throw new InvalidDataException($"Unsupported list '{field.Name}'."),
                _ => value
            });
        }
        return new ReadOnlyDictionary<string, object>(values);
    }

    private static IReadOnlyList<ReadOnlyMemory<byte>> StringList(IMessage wrapper)
    {
        var bytes = (IEnumerable<ByteString>)wrapper.Descriptor.FindFieldByNumber(1).Accessor.GetValue(wrapper);
        return Array.AsReadOnly(bytes.Select(b => b.Memory).ToArray());
    }

    // One stream for dynamic rows and packed fields avoids copying whole submessages.
    private static long ReadEnd(CodedInputStream input, long parentEnd)
    {
        var size = input.ReadLength();
        var end = input.Position + size;
        if (size < 0 || end > parentEnd)
            throw new InvalidDataException("Field length exceeds the enclosing message.");
        return end;
    }

    private static void CheckEnd(CodedInputStream input, long end)
    {
        if (input.Position != end) throw new InvalidDataException("Message length or row count mismatch.");
    }

    private static string ReadText(CodedInputStream input) => Utf8.GetString(input.ReadBytes().Span);

    // Only the decoder can append. The resulting object exposes a read-only collection to callers.
    private sealed class Values<T>() : ReadOnlyCollection<T>(new List<T>())
    {
        internal void Append(T item) => Items.Add(item);
    }

    private static ReadField Bind<T>(string name, bool repeated, uint expectedWire, Func<CodedInputStream, long, T> read)
        where T : notnull
    {
        return (input, end, wire, values) =>
        {
            var packed = repeated && expectedWire != 2 && wire == 2;
            if (!packed && wire != expectedWire)
                throw new InvalidDataException($"Invalid wire type {wire} for '{name}'.");
            if (!repeated)
            {
                if (!values.TryAdd(name, read(input, end)))
                    throw new InvalidDataException($"Duplicate scalar '{name}'.");
                return;
            }
            if (!values.TryGetValue(name, out var value))
                values.Add(name, value = new Values<T>());
            var list = (Values<T>)value;
            if (!packed)
            {
                list.Append(read(input, end));
                return;
            }
            var packedEnd = ReadEnd(input, end);
            while (input.Position < packedEnd) list.Append(read(input, packedEnd));
            CheckEnd(input, packedEnd);
        };
    }

    private static IReadOnlyList<ReadOnlyMemory<byte>> ReadStringList(CodedInputStream input, long parentEnd)
    {
        var end = ReadEnd(input, parentEnd);
        var list = new Values<ReadOnlyMemory<byte>>();
        while (input.Position < end)
        {
            if (input.ReadTag() != 10) throw new InvalidDataException("Unknown StringList field.");
            list.Append(input.ReadBytes().Memory);
        }
        CheckEnd(input, end);
        return list;
    }

    private static void ParseSchema(string name, string schema, List<TableColumn> columns,
        Dictionary<int, ReadField> readers, List<string> metadata)
    {
        var tokens = new SchemaReader(schema);
        if (tokens.Take("syntax"))
        {
            tokens.Expect("=");
            tokens.Expect("\"proto2\"");
            tokens.Expect(";");
        }
        // Older exports declare the list wrapper before the row message, newer ones inside it.
        var wrapper = "StringList_" + name;
        tokens.Expect("message");
        var hasWrapper = tokens.Take(wrapper);
        if (hasWrapper)
        {
            tokens.ExpectArray("bytes");
            tokens.Expect("message");
        }
        if (tokens.Identifier() != name) throw new InvalidDataException("Row message name mismatch.");
        tokens.Expect("{");
        if (!hasWrapper && tokens.Take("message"))
        {
            tokens.Expect(wrapper);
            tokens.ExpectArray("bytes");
            hasWrapper = true;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!tokens.Take("}"))
        {
            var repeated = tokens.Take("repeated");
            if (!repeated) tokens.Expect("optional");
            var type = tokens.Identifier();
            var field = tokens.Identifier();
            tokens.Expect("=");
            var number = tokens.Number();
            tokens.Expect(";");
            var wrapped = hasWrapper && type == wrapper;
            ReadField read = type switch
            {
                "uint32" => Bind(field, repeated, 0, static (s, _) => s.ReadUInt32()),
                "int32" => Bind(field, repeated, 0, static (s, _) => s.ReadInt32()),
                "uint64" => Bind(field, repeated, 0, static (s, _) => s.ReadUInt64()),
                "int64" => Bind(field, repeated, 0, static (s, _) => s.ReadInt64()),
                "bool" => Bind(field, repeated, 0, static (s, _) => s.ReadBool()),
                "float" => Bind(field, repeated, 5, static (s, _) => s.ReadFloat()),
                "double" => Bind(field, repeated, 1, static (s, _) => s.ReadDouble()),
                "bytes" => Bind(field, repeated, 2, static (s, _) => s.ReadBytes().Memory),
                "string" => Bind(field, repeated, 2, static (s, _) => ReadText(s)),
                _ when wrapped => Bind(field, repeated, 2, ReadStringList),
                _ => throw new InvalidDataException($"Unsupported column type '{type}'.")
            };
            if (!names.Add(field) || !readers.TryAdd(number, read))
                throw new InvalidDataException($"Duplicate column '{field}' or field number {number}.");
            if (wrapped)
            {
                metadata.Add(field);
                type = repeated ? "bytes[]" : "bytes";
            }
            columns.Add(new TableColumn(field, number, type, repeated || wrapped));
        }
        tokens.Expect("message");
        tokens.Expect(name + "_ARRAY");
        tokens.ExpectArray(name);
        tokens.ExpectEnd();
    }

    // Only the proto2 subset emitted by the table exporter is accepted.
    private ref struct SchemaReader(string schema)
    {
        private ReadOnlySpan<char> rest = schema.AsSpan();

        private void SkipTrivia()
        {
            rest = rest.TrimStart();
            while (rest.StartsWith("/*"))
            {
                var stop = rest[2..].IndexOf("*/");
                if (stop < 0) throw new InvalidDataException("Unterminated schema comment.");
                rest = rest[(stop + 4)..].TrimStart();
            }
        }

        private static bool Word(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

        internal bool Take(string token)
        {
            SkipTrivia();
            if (!rest.StartsWith(token) ||
                (Word(token[^1]) && rest.Length > token.Length && Word(rest[token.Length]))) return false;
            rest = rest[token.Length..];
            return true;
        }

        internal void Expect(string token)
        {
            if (!Take(token)) throw new InvalidDataException($"Expected '{token}' in schema.");
        }

        internal string Identifier()
        {
            SkipTrivia();
            if (rest.IsEmpty || !(char.IsAsciiLetter(rest[0]) || rest[0] == '_'))
                throw new InvalidDataException("Expected identifier in schema.");
            var size = 1;
            while (size < rest.Length && Word(rest[size])) size++;
            var text = rest[..size].ToString();
            rest = rest[size..];
            return text;
        }

        internal int Number()
        {
            SkipTrivia();
            var size = 0;
            while (size < rest.Length && char.IsAsciiDigit(rest[size])) size++;
            if (!int.TryParse(rest[..size], out var number) ||
                number is < 1 or > 536870911 or (>= 19000 and <= 19999))
                throw new InvalidDataException("Invalid schema field number.");
            rest = rest[size..];
            return number;
        }

        internal void ExpectArray(string type)
        {
            Expect("{");
            Expect("repeated");
            Expect(type);
            Expect("items");
            Expect("=");
            Expect("1");
            Expect(";");
            Expect("}");
        }

        internal void ExpectEnd()
        {
            SkipTrivia();
            if (!rest.IsEmpty) throw new InvalidDataException("Unexpected schema suffix.");
        }
    }
}
