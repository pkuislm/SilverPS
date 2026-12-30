using System.Globalization;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace.Game.World;

public sealed class PatrolMonsterPositionCatalog
{
    private static readonly TimeSpan ServerOffset = TimeSpan.FromHours(8);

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

    private readonly TimeProvider _clock;
    private readonly Dictionary<ulong, PatrolEntry> _byId = [];
    private readonly Dictionary<ulong, List<PatrolEntry>> _byBlockId = [];
    private readonly Dictionary<uint, uint> _refreshConfigById = [];
    private readonly Dictionary<uint, (uint Type, uint Param01, uint Param02)> _refreshConfigs = [];

    public int Count => _byId.Count;

    public PatrolMonsterPositionCatalog(ITableManager tables, string? configPath = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        if (tables.TryGet("P_RefreshTable", out _))
        {
            foreach (var r in tables.Rows<P_RefreshTable>())
            {
                if (r.ID != 0)
                    _refreshConfigs[r.ID] = (r.RefreshType, r.Param01, r.Param02);
            }
        }

        var blockById = new Dictionary<ulong, ulong>();
        if (tables.TryGet("P_PatrolMonsterClusterTable", out _))
        {
            foreach (var monster in tables.Rows<P_PatrolMonsterClusterTable>())
            {
                if (monster.ID == 0) continue;
                var mid = (ulong)monster.ID;
                var bid = monster.BlockID > 0 ? (ulong)monster.BlockID : 0UL;
                blockById[mid] = bid;
                if (monster.ID > 0 && monster.RefreshConfigId > 0)
                    _refreshConfigById[(uint)monster.ID] = (uint)monster.RefreshConfigId;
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

    public long ComputeCooldownExpiry(uint clusterId, DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? _clock.GetUtcNow();
        if (_refreshConfigById.TryGetValue(clusterId, out var cfgId) &&
            _refreshConfigs.TryGetValue(cfgId, out var cfg))
        {
            if (cfg.Type == 1)
                return long.MaxValue;
            if (cfg.Type == 2)
                return now.ToUnixTimeSeconds() + Math.Max(1u, cfg.Param01);
            if (cfg.Type == 4)
            {
                var local = now.ToOffset(ServerOffset);
                var shifted = local.AddHours(-4);
                var daysUntilMonday = ((int)DayOfWeek.Monday - (int)shifted.DayOfWeek + 7) % 7;
                if (daysUntilMonday == 0) daysUntilMonday = 7;
                return new DateTimeOffset(shifted.Date.AddDays(daysUntilMonday).AddHours(4), ServerOffset)
                    .ToUnixTimeSeconds();
            }
        }

        var localNow = now.ToOffset(ServerOffset);
        var shiftedNow = localNow.AddHours(-4);
        return new DateTimeOffset(shiftedNow.Date.AddDays(1).AddHours(4), ServerOffset).ToUnixTimeSeconds();
    }

    public SC_Patrol_Monster_Res GetCooldowns(GameplayState state)
    {
        var nowTs = _clock.GetUtcNow().ToUnixTimeSeconds();
        var rsp = new SC_Patrol_Monster_Res();
        foreach (var (clusterId, expireTs) in state.PatrolMonsterCooldowns.OrderBy(static kv => kv.Key))
        {
            if (expireTs > nowTs)
                rsp.CdMonsters.Add(clusterId);
        }
        return rsp;
    }

    public bool OnBattleLeft(GameplayContext ctx, CS_Leave_Battle req)
    {
        if (req.BattleType != EBattleType.EnmBattleTypePatrol ||
            req.BattleResult != EBattleResultType.EnmBattleResultTypeSuccess)
            return false;
        var clusterId = req.BattleInstId != 0
            ? req.BattleInstId
            : (req.BattlePlayId is > 0 and <= uint.MaxValue ? (uint)req.BattlePlayId : 0u);
        if (clusterId == 0) return false;
        ctx.State.PatrolMonsterCooldowns[clusterId] = ComputeCooldownExpiry(clusterId);
        ctx.Notify(EClientServerCmds.ScPatrolMonsterNtf, new SC_Patrol_Monster_Ntf
        {
            MonsterId = clusterId,
            CdIsOk = false
        });
        return true;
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
