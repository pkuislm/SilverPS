using System.Globalization;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace.Game.World;

public sealed class FunctionalNpcPositionCatalog
{
    public const int MaxMapIdsPerQuery = 2000;
    public const int MaxNpcIdsPerQuery = 200;

    internal sealed class FunctionalNpcPositionsDocument
    {
        public string Source { get; set; } = "";
        public Dictionary<string, int[]> Positions { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed record NpcEntry(ulong Id, ulong MapId, int PosX, int PosY, int PosZ, int RotX, int RotY, int RotZ)
    {
        public NpcPos ToProto() => new()
        {
            Id = Id,
            Pos = new Vector3Int { X = PosX, Y = PosY, Z = PosZ },
            Rot = new Vector3Int { X = RotX, Y = RotY, Z = RotZ }
        };
    }

    private readonly Dictionary<ulong, NpcEntry> _byId = [];
    private readonly Dictionary<ulong, List<NpcEntry>> _byMapId = [];

    public int Count => _byId.Count;

    public FunctionalNpcPositionCatalog(ITableManager tables, string? configPath = null)
    {
        var mapIdByNpc = new Dictionary<ulong, ulong>();

        void AddTableRow(ulong id, ulong mapId, IReadOnlyList<ByteString>? posItems, IReadOnlyList<ByteString>? rotItems)
        {
            if (id == 0) return;
            if (mapId != 0)
                mapIdByNpc.TryAdd(id, mapId);
            if (_byId.ContainsKey(id)) return;
            if (!TryParseScaledTriplet(posItems, out var px, out var py, out var pz)) return;
            TryParseScaledTriplet(rotItems, out var rx, out var ry, out var rz);
            _byId[id] = new NpcEntry(id, mapId, px, py, pz, rx, ry, rz);
        }

        if (tables.TryGet("P_FunctionalNPCTable", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable>())
                AddTableRow(npc.ID, npc.MapID, npc.Position?.Items, npc.Rotation?.Items);
        }
        if (tables.TryGet("P_FunctionalNPCTable_Main", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable_Main>())
                AddTableRow(npc.ID, npc.MapID, npc.Position?.Items, npc.Rotation?.Items);
        }
        if (tables.TryGet("P_FunctionalNPCTable_QD", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable_QD>())
                AddTableRow(npc.ID, npc.MapID, npc.Position?.Items, npc.Rotation?.Items);
        }

        if (tables.TryGet("P_FunctionalNPC_Com", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPC_Com>())
                if (npc.ID != 0 && npc.MapID != 0)
                    mapIdByNpc.TryAdd(npc.ID, npc.MapID);
        }
        if (tables.TryGet("P_FunctionalNPC_Com_QD", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPC_Com_QD>())
                if (npc.ID != 0 && npc.MapID != 0)
                    mapIdByNpc.TryAdd(npc.ID, npc.MapID);
        }

        var path = configPath ?? ConfigFileLocator.TryResolve("functional-npc-positions.json");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            var doc = AotJson.Deserialize<FunctionalNpcPositionsDocument>(
                File.ReadAllText(path), AotJson.Exact)
                ?? throw new InvalidDataException($"Failed to parse {path}.");

            foreach (var (idText, values) in doc.Positions)
            {
                if (!ulong.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id == 0)
                    continue;
                if (values is not { Length: >= 3 }) continue;

                var mapId = mapIdByNpc.GetValueOrDefault(id, 0UL);
                if (mapId == 0 && _byId.TryGetValue(id, out var existing))
                    mapId = existing.MapId;
                if (mapId == 0) continue;

                var rx = values.Length >= 4 ? values[3] : 0;
                var ry = values.Length >= 5 ? values[4] : 0;
                var rz = values.Length >= 6 ? values[5] : 0;
                _byId[id] = new NpcEntry(id, mapId, values[0], values[1], values[2], rx, ry, rz);
            }
        }

        foreach (var entry in _byId.Values)
        {
            if (entry.MapId == 0) continue;
            if (!_byMapId.TryGetValue(entry.MapId, out var list))
                _byMapId[entry.MapId] = list = [];
            list.Add(entry);
        }
        foreach (var list in _byMapId.Values)
            list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    public bool TryGet(ulong id, out NpcPos pos)
    {
        if (_byId.TryGetValue(id, out var entry))
        {
            pos = entry.ToProto();
            return true;
        }
        pos = default!;
        return false;
    }

    public SC_Npc_Pos_Res QueryByMaps(IReadOnlyCollection<ulong> mapIds)
    {
        var rsp = new SC_Npc_Pos_Res();
        if (mapIds.Count == 0) return rsp;
        var wanted = new HashSet<ulong>();
        foreach (var mapId in mapIds)
        {
            if (wanted.Add(mapId) && wanted.Count >= MaxMapIdsPerQuery)
                break;
        }
        var seen = new HashSet<ulong>();
        foreach (var mapId in wanted)
        {
            if (!_byMapId.TryGetValue(mapId, out var entries)) continue;
            foreach (var entry in entries)
                if (seen.Add(entry.Id))
                    rsp.Npcs.Add(entry.ToProto());
        }
        return rsp;
    }

    public SC_Npc_Pos_By_Id_Res QueryByIds(IReadOnlyCollection<ulong> npcIds)
    {
        var rsp = new SC_Npc_Pos_By_Id_Res();
        if (npcIds.Count == 0) return rsp;
        var seen = new HashSet<ulong>();
        foreach (var id in npcIds)
        {
            if (!seen.Add(id)) continue;
            if (_byId.TryGetValue(id, out var entry))
                rsp.Npcs.Add(entry.ToProto());
            if (seen.Count >= MaxNpcIdsPerQuery)
                break;
        }
        return rsp;
    }

    private static bool TryParseScaledTriplet(IReadOnlyList<ByteString>? items, out int x, out int y, out int z)
    {
        x = y = z = 0;
        if (items == null || items.Count < 4) return false;
        x = ParseScaledCoord(items[1]);
        y = ParseScaledCoord(items[2]);
        z = ParseScaledCoord(items[3]);
        return true;
    }

    private static int ParseScaledCoord(ByteString value) =>
        double.TryParse(value.ToStringUtf8(), NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            ? checked((int)Math.Round(num * 100.0))
            : 0;
}
