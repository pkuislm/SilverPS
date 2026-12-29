using System.Globalization;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace.Game.World;

public sealed class PatrolMonsterPositionCatalog
{
    public sealed class PatrolMonsterPositionsDocument
    {
        public string Source { get; set; } = "";
        public Dictionary<string, int[]> Positions { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed record PatrolEntry(ulong Id, ulong BlockId, int PosX, int PosY, int PosZ, int RotX, int RotY, int RotZ)
    {
        public MonsterPos ToProto() => new()
        {
            Id = (long)Id,
            Pos = new Vector3Int { X = PosX, Y = PosY, Z = PosZ },
            Rot = new Vector3Int { X = RotX, Y = RotY, Z = RotZ }
        };
    }

    private readonly Dictionary<ulong, PatrolEntry> _byId = [];
    private readonly Dictionary<ulong, List<PatrolEntry>> _byBlockId = [];

    public int Count => _byId.Count;

    public PatrolMonsterPositionCatalog(ITableManager tables, string? configPath = null)
    {
        var blockById = new Dictionary<ulong, ulong>();
        if (tables.TryGet("P_PatrolMonsterClusterTable", out _))
        {
            foreach (var monster in tables.Rows<P_PatrolMonsterClusterTable>())
            {
                if (monster.ID == 0) continue;
                var mid = (ulong)monster.ID;
                var bid = monster.BlockID > 0 ? (ulong)monster.BlockID : 0UL;
                blockById[mid] = bid;
                if (TryParseScaledTriplet(monster.Position?.Items, out var px, out var py, out var pz))
                {
                    TryParseScaledTriplet(monster.Rotation?.Items, out var rx, out var ry, out var rz);
                    _byId[mid] = new PatrolEntry(mid, bid, px, py, pz, rx, ry, rz);
                }
            }
        }

        var path = configPath ?? ConfigFileLocator.TryResolve("patrol-monster-positions.json");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            var doc = AotJson.Deserialize<PatrolMonsterPositionsDocument>(
                File.ReadAllText(path), AotJson.Exact)
                ?? throw new InvalidDataException($"Failed to parse {path}.");

            foreach (var (idText, values) in doc.Positions)
            {
                if (!ulong.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id == 0)
                    continue;
                if (values is not { Length: >= 3 }) continue;

                var blockId = blockById.GetValueOrDefault(id, 0UL);
                if (blockId == 0 && _byId.TryGetValue(id, out var existing))
                    blockId = existing.BlockId;
                var rx = values.Length >= 4 ? values[3] : 0;
                var ry = values.Length >= 5 ? values[4] : 0;
                var rz = values.Length >= 6 ? values[5] : 0;
                _byId[id] = new PatrolEntry(id, blockId, values[0], values[1], values[2], rx, ry, rz);
            }
        }

        foreach (var entry in _byId.Values)
        {
            if (entry.BlockId == 0) continue;
            if (!_byBlockId.TryGetValue(entry.BlockId, out var list))
                _byBlockId[entry.BlockId] = list = [];
            list.Add(entry);
        }
        foreach (var list in _byBlockId.Values)
            list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    public bool TryGet(ulong id, out MonsterPos pos)
    {
        if (_byId.TryGetValue(id, out var entry))
        {
            pos = entry.ToProto();
            return true;
        }
        pos = default!;
        return false;
    }

    public SC_Patrol_Monster_Pos_Res QueryByBlocks(IEnumerable<long> blockIds)
    {
        var rsp = new SC_Patrol_Monster_Pos_Res();
        var seen = new HashSet<ulong>();
        foreach (var rawBlockId in blockIds)
        {
            if (rawBlockId <= 0) continue;
            var blockId = (ulong)rawBlockId;
            if (!_byBlockId.TryGetValue(blockId, out var entries)) continue;
            foreach (var entry in entries)
                if (seen.Add(entry.Id))
                    rsp.Monsters.Add(entry.ToProto());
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
