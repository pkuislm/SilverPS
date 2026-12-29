using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf.Reflection;
using SilverPalace.Resource;

namespace SilverPalace.Network;

public sealed record CommandInfo(int Id, string Name, string Type, string Channel, int? Pair);

internal static class ProtocolIndex
{
    public static FrozenDictionary<int, CommandInfo> Read(string directory, JsonElement stats)
    {
        var bytes = File.ReadAllBytes(Path.Combine(directory, "SilverPalace.pb"));
        SnapshotChecks.VerifyHash(bytes, stats.Text("descriptor_sha256"), "SilverPalace.pb");
        var descriptors = FileDescriptorSet.Parser.ParseFrom(bytes);
        VerifyCompiledTypes(descriptors);
        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "Protocols.json")));
        var root = index.RootElement;
        var messages = IndexByName(root.GetProperty("messages"));
        var enums = IndexByName(root.GetProperty("enums"));
        var commandTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        var commandIds = new Dictionary<int, string>();
        int fields = 0, values = 0;

        void VerifyEnum(string prefix, EnumDescriptorProto descriptor)
        {
            var name = prefix + descriptor.Name;
            if (!enums.Remove(name, out var json))
                throw new InvalidDataException($"Enum {name} missing from Protocols.json.");
            var entries = json.GetProperty("values");
            if (entries.GetArrayLength() != descriptor.Value.Count)
                throw new InvalidDataException($"Enum size mismatch for {name}.");
            var i = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var expected = descriptor.Value[i++];
                if (entry.Text("name") != expected.Name || entry.GetProperty("number").GetInt32() != expected.Number)
                    throw new InvalidDataException($"Enum mismatch in {name} at {expected.Name}.");
                if (descriptor.Name == "EClientServerCmds" && !commandIds.TryAdd(expected.Number, expected.Name))
                    throw new InvalidDataException($"Duplicate command number {expected.Number}.");
            }
            values += i;
        }

        void VerifyMessage(string prefix, DescriptorProto descriptor)
        {
            var name = prefix + descriptor.Name;
            if (!messages.Remove(name, out var json))
                throw new InvalidDataException($"Message {name} missing from Protocols.json.");
            var entries = json.GetProperty("fields");
            if (entries.GetArrayLength() != descriptor.Field.Count)
                throw new InvalidDataException($"Field count mismatch for {name}.");
            var i = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var field = descriptor.Field[i++];
                var type = field.TypeName.Length > 0 ? field.TypeName.TrimStart('.') : field.Type.ToString().ToLowerInvariant();
                var label = field.Label switch
                {
                    FieldDescriptorProto.Types.Label.Repeated => "repeated",
                    FieldDescriptorProto.Types.Label.Required => "required",
                    _ => field.Proto3Optional ? "optional" : ""
                };
                if (entry.Text("name") != field.Name || entry.GetProperty("number").GetInt32() != field.Number ||
                    entry.Text("type") != type || entry.Text("label") != label)
                    throw new InvalidDataException($"Field mismatch for {name}.{field.Name}.");
            }
            fields += i;
            foreach (Match match in Regex.Matches(json.Text("comment"), @"@cmd\s+(\w+)"))
                if (!commandTypes.TryAdd(match.Groups[1].Value, name))
                    throw new InvalidDataException($"Duplicate @cmd in {name}.");
            foreach (var nested in descriptor.NestedType) VerifyMessage(name + ".", nested);
            foreach (var nested in descriptor.EnumType) VerifyEnum(name + ".", nested);
        }

        foreach (var file in descriptors.File)
        {
            var prefix = file.Package.Length == 0 ? "" : file.Package + ".";
            foreach (var message in file.MessageType) VerifyMessage(prefix, message);
            foreach (var item in file.EnumType) VerifyEnum(prefix, item);
        }
        if (messages.Count != 0 || enums.Count != 0 || commandIds.Count == 0 ||
            descriptors.File.Count != stats.GetProperty("files").GetInt32() ||
            root.GetProperty("messages").GetArrayLength() != stats.GetProperty("messages").GetInt32() ||
            root.GetProperty("enums").GetArrayLength() != stats.GetProperty("enums").GetInt32() ||
            fields != stats.GetProperty("fields").GetInt32() || values != stats.GetProperty("enum_values").GetInt32() ||
            commandIds.Count != stats.GetProperty("commands").GetInt32() ||
            commandTypes.Count != stats.GetProperty("mapped").GetInt32())
            throw new InvalidDataException("Protocol index counts differ from the snapshot or descriptor set.");

        var commands = new Dictionary<int, CommandInfo>();
        var hasLua = stats.GetProperty("lua_types").GetInt32() > 0;
        int linked = 0, paired = 0;
        foreach (var row in root.GetProperty("commands").EnumerateArray())
        {
            var id = row.GetProperty("id").GetInt32();
            var name = row.Text("name");
            var type = row.Text("type");
            var channel = row.Text("channel");
            var peer = row.GetProperty("pair");
            int? pair = peer.ValueKind == JsonValueKind.Null ? null : peer.GetInt32();
            var expected = commandTypes.GetValueOrDefault(name, "");
            var luaName = row.Text("lua_name");
            var send = luaName.StartsWith("CS_", StringComparison.Ordinal);
            var route = send ? (row.GetProperty("udp_flag").GetBoolean() ? "UDP" : "TCP") : "";
            if (!commandIds.Remove(id, out var official) || official != name || expected != type ||
                row.Text("lua_type") != (hasLua ? type : "") || channel != route ||
                (luaName.Length != 0) != (hasLua && type.Length != 0))
                throw new InvalidDataException($"Inconsistent command {id} ({name}).");
            if (luaName.Length != 0) linked++;
            if (pair.HasValue) paired++;
            commands.Add(id, new CommandInfo(id, name, type, channel, pair));
        }
        if (commandIds.Count > 0 || linked != stats.GetProperty("lua_types").GetInt32()
            || paired != 2 * stats.GetProperty("lua_pairs").GetInt32())
            throw new InvalidDataException("Incomplete command index.");
        foreach (var command in commands.Values)
            if (command.Pair is int peer && (peer == command.Id || commands.GetValueOrDefault(peer)?.Pair != command.Id))
                throw new InvalidDataException($"Invalid command pair {command.Id} / {peer}.");
        return commands.ToFrozenDictionary();
    }

    private static void VerifyCompiledTypes(FileDescriptorSet descriptors)
    {
        var network = Pb.Network.NetworkReflection.Descriptor;
        var messages = network.MessageTypes.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var enums = network.EnumTypes.ToDictionary(e => e.Name, StringComparer.Ordinal);
        foreach (var file in descriptors.File)
        {
            if (file.Package != network.Package || file.Syntax != "proto3")
                throw new InvalidDataException($"Unexpected network package or syntax in {file.Name}.");
            foreach (var expected in file.MessageType)
            {
                if (!messages.Remove(expected.Name, out var message) || message.Parser is null ||
                    !CompiledDefinition(message).Equals(expected))
                    throw new InvalidDataException($"Rebuild SilverPalace for network message {expected.Name}.");
            }
            foreach (var expected in file.EnumType)
                if (!enums.Remove(expected.Name, out var item) || !item.ToProto().Equals(expected))
                    throw new InvalidDataException($"Rebuild SilverPalace for network enum {expected.Name}.");
        }
        if (messages.Count != 0 || enums.Count != 0)
            throw new InvalidDataException("SilverPalace contains network types absent from this snapshot.");
    }

    private static DescriptorProto CompiledDefinition(MessageDescriptor message)
    {
        // protoc omits inferred JSON names from the descriptor embedded in generated C#.
        var definition = message.ToProto();
        foreach (var field in message.Fields.InDeclarationOrder())
            definition.Field[field.Index].JsonName = field.JsonName;
        foreach (var nested in message.NestedTypes)
            definition.NestedType[nested.Index] = CompiledDefinition(nested);
        return definition;
    }

    private static Dictionary<string, JsonElement> IndexByName(JsonElement array)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var row in array.EnumerateArray())
            if (!result.TryAdd(row.Text("name"), row))
                throw new InvalidDataException($"Duplicate protocol type {row.Text("name")}.");
        return result;
    }
}
