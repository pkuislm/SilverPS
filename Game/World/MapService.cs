using System.Globalization;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Resource;

namespace SilverPalace.Game.World;

public sealed record ReturnPoint(ulong MapId, int[] Position, int[] Rotation)
{
    internal static ReturnPoint Parse(string map, string position, string rotation)
    {
        static int[] Triplet(string text)
        {
            var parts = text.Split(',');
            if (parts.Length != 3) throw new RuleViolation("invalid_return_point");
            return parts.Select(n => checked((int)Math.Round(double.Parse(n, CultureInfo.InvariantCulture)))).ToArray();
        }
        return new(ulong.Parse(map, CultureInfo.InvariantCulture), Triplet(position), Triplet(rotation));
    }
}

public sealed record MapEntry(ulong Id, int WorldType, uint WorldId, ReturnPoint? Spawn = null,
    ulong SavepointId = 0, ulong TeleportId = 0, bool UseWorldSavepoint = false,
    Vector3Int? LogoutLocationHint = null)
{
    public EnmBornPosType Born => Spawn != null ? EnmBornPosType.EnmBornPosition :
        TeleportId != 0 ? EnmBornPosType.EnmBornTeleport :
        (SavepointId != 0 || UseWorldSavepoint) ? EnmBornPosType.EnmBornSavePoint :
        EnmBornPosType.EnmBornDefaultPos;
    public Vector3Int? Location => Vector(Spawn?.Position) ?? LogoutLocationHint;
    public Vector3Int? Rotation => Vector(Spawn?.Rotation);
    private static Vector3Int? Vector(int[]? values) => values is { Length: 3 } ?
        new Vector3Int { X = values[0], Y = values[1], Z = values[2] } : null;
}

public sealed class MapService(ITableManager tables)
{
    public const uint DefaultTeleportTemplateId = 241406002;
    private readonly HashSet<uint> _defaultSavepointWorlds = BuildDefaultSavepointWorlds(tables);

    internal static IEnumerable<(ulong Id, ulong MapId, int Type, ulong TemplateId, string ExtraInfo)> EnumerateAllFunctionalNpcs(ITableManager tables)
    {
        if (tables.TryGet("P_FunctionalNPCTable_QD", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable_QD>())
                yield return (npc.ID, npc.MapID, npc.Type, npc.TemplateID, npc.ExtraInfo.IsEmpty ? "" : npc.ExtraInfo.ToStringUtf8());
        }
        if (tables.TryGet("P_FunctionalNPC_Com_QD", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPC_Com_QD>())
                yield return (npc.ID, npc.MapID, npc.Type, npc.TemplateID, npc.ExtraInfo.IsEmpty ? "" : npc.ExtraInfo.ToStringUtf8());
        }
        if (tables.TryGet("P_FunctionalNPC_Com", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPC_Com>())
                yield return (npc.ID, npc.MapID, npc.Type, npc.TemplateID, npc.ExtraInfo.IsEmpty ? "" : npc.ExtraInfo.ToStringUtf8());
        }
        if (tables.TryGet("P_FunctionalNPCTable_Main", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable_Main>())
                yield return (npc.ID, npc.MapID, npc.Type, npc.TemplateID, npc.ExtraInfo.IsEmpty ? "" : npc.ExtraInfo.ToStringUtf8());
        }
        if (tables.TryGet("P_FunctionalNPCTable", out _))
        {
            foreach (var npc in tables.Rows<P_FunctionalNPCTable>())
                yield return (npc.ID, npc.MapID, npc.Type, npc.TemplateID, npc.ExtraInfo.IsEmpty ? "" : npc.ExtraInfo.ToStringUtf8());
        }
    }

    internal static bool TryGetAnyFunctionalNpc(ITableManager tables, ulong id, out ulong mapId, out int type, out ulong templateId)
    {
        if (tables.TryGet<P_FunctionalNPCTable_QD>(id, out var qdNpc))
        {
            mapId = qdNpc.MapID; type = qdNpc.Type; templateId = qdNpc.TemplateID; return true;
        }
        if (tables.TryGet<P_FunctionalNPC_Com_QD>(id, out var comQdNpc))
        {
            mapId = comQdNpc.MapID; type = comQdNpc.Type; templateId = comQdNpc.TemplateID; return true;
        }
        if (tables.TryGet<P_FunctionalNPC_Com>(id, out var comNpc))
        {
            mapId = comNpc.MapID; type = comNpc.Type; templateId = comNpc.TemplateID; return true;
        }
        if (tables.TryGet<P_FunctionalNPCTable_Main>(id, out var mainNpc))
        {
            mapId = mainNpc.MapID; type = mainNpc.Type; templateId = mainNpc.TemplateID; return true;
        }
        if (tables.TryGet<P_FunctionalNPCTable>(id, out var baseNpc))
        {
            mapId = baseNpc.MapID; type = baseNpc.Type; templateId = baseNpc.TemplateID; return true;
        }
        mapId = 0; type = 0; templateId = 0; return false;
    }

    private static HashSet<uint> BuildDefaultSavepointWorlds(ITableManager tables)
    {
        var worlds = new HashSet<uint>();
        foreach (var npc in EnumerateAllFunctionalNpcs(tables))
        {
            if (npc.Type != 101) continue;
            if (!tables.TryGet<P_SavePointTemplateTable>(npc.TemplateId, out var tpl) || !tpl.BDefault) continue;
            if (tables.TryGet<P_MapDataTable>(npc.MapId, out var map) && map.BClientOnly == 0)
                worlds.Add(map.WorldID);
        }
        return worlds;
    }

    internal static P_MapDataTable? SavepointMap(ITableManager tables, ulong id) =>
        TryGetAnyFunctionalNpc(tables, id, out var mapId, out var type, out var templateId) && type == 101 &&
        tables.TryGet<P_SavePointTemplateTable>(templateId, out _) &&
        tables.TryGet<P_MapDataTable>(mapId, out var map) && map.BClientOnly == 0 ? map : null;

    internal static bool IsDefaultSavepoint(ITableManager tables, ulong id) =>
        TryGetAnyFunctionalNpc(tables, id, out _, out var type, out var templateId) && type == 101 &&
        tables.TryGet<P_SavePointTemplateTable>(templateId, out var tpl) && tpl.BDefault;

    internal static P_MapDataTable? TeleportMap(ITableManager tables, ulong id, out bool isDefault)
    {
        isDefault = false;
        if (!TryGetAnyFunctionalNpc(tables, id, out var mapId, out var type, out var templateId) || type != 106)
            return null;
        if (!tables.TryGet<P_MapDataTable>(mapId, out var map) || map.BClientOnly != 0) return null;
        isDefault = templateId == DefaultTeleportTemplateId;
        return map;
    }

    public MapEntry Enter(GameplayContext ctx, ulong mapId, int type, ulong savepoint, ulong teleport)
    {
        if (!tables.TryGet<P_MapDataTable>(mapId, out var row) || mapId > long.MaxValue)
            throw new RuleViolation("missing_map");
        if (row.BClientOnly != 0 || (type != 0 && type != row.WorldType))
            throw new RuleViolation("map_condition");
        if (savepoint != 0 && teleport != 0)
            throw new RuleViolation("map_condition");
        if (teleport != 0)
        {
            var tpMap = TeleportMap(tables, teleport, out var defaultTp);
            if (tpMap == null || tpMap.WorldID != row.WorldID || (!defaultTp && !ctx.State.UnlockedTeleports.Contains(teleport)))
                throw new RuleViolation("locked_teleport");
        }

        // The client selects a savepoint by host world, including points in another subregion and BDefault points.
        bool Available(ulong id) => id != 0 &&
            (ctx.State.UnlockedSavepoints.Contains(id) || IsDefaultSavepoint(tables, id)) &&
            SavepointMap(tables, id)?.WorldID == row.WorldID;
        if (savepoint != 0 && !Available(savepoint)) throw new RuleViolation("locked_savepoint");
        if (ctx.Player.PendingMap is { } pending)
            return pending.Id == mapId &&
                   (savepoint == 0 || pending.SavepointId == savepoint) &&
                   (teleport == 0 || pending.TeleportId == teleport)
                ? pending : throw new RuleViolation("map_condition");
        var spawn = savepoint == 0 && teleport == 0 && ctx.State.ReturnPoint?.MapId == mapId ? ctx.State.ReturnPoint : null;
        var worldLoc = ctx.Player.LastWorldLocation ?? ctx.State.LastWorldLocation;
        if (spawn == null && savepoint == 0 && teleport == 0 && row.WorldType == 1 &&
            ctx.Player.CurrentMap is { WorldType: not 1 } && worldLoc?.MapId == mapId)
        {
            spawn = new ReturnPoint(mapId, worldLoc.Position, []);
        }
        var logoutHint = spawn == null && worldLoc != null && (row.WorldType != 1 || worldLoc.MapId == mapId)
            ? new Vector3Int { X = worldLoc.Position[0], Y = worldLoc.Position[1], Z = worldLoc.Position[2] }
            : null;
        if (spawn == null && teleport == 0 && savepoint == 0 && Available(ctx.State.CurrentSavepoint))
            savepoint = ctx.State.CurrentSavepoint;
        var useWorldSavepoint = spawn == null && teleport == 0 &&
            (savepoint != 0 || _defaultSavepointWorlds.Contains(row.WorldID) ||
             ctx.State.UnlockedSavepoints.Any(id => SavepointMap(tables, id)?.WorldID == row.WorldID));
        var entry = new MapEntry(mapId, row.WorldType, row.WorldID, spawn, savepoint, teleport, useWorldSavepoint, logoutHint);
        ctx.AfterCommit(() => ctx.Player.PendingMap = entry);
        return entry;
    }

    public MapEntry Finish(GameplayContext ctx, ulong mapId, int type)
    {
        var player = ctx.Player;
        // A duplicate finish may repeat the snapshot, but must never commit another transition.
        var entry = player.PendingMap ?? player.CurrentMap;
        if (entry == null || entry.Id != mapId || (type != 0 && type != entry.WorldType))
            throw new RuleViolation("map_condition");
        if (player.PendingMap == null) return entry;

        var worldMap = entry.WorldType == 1 ? mapId : player.Profile.WorldMapId;
        var profile = player.Profile with { MapId = mapId, WorldMapId = worldMap };
        ctx.Transition = profile;
        if (player.Profile.WorldMapId != worldMap) ctx.State.TimeLock = null;
        if (entry.SavepointId != 0) ctx.State.CurrentSavepoint = entry.SavepointId;
        if (ctx.State.ReturnPoint?.MapId == mapId) ctx.State.ReturnPoint = null;
        if (entry.WorldType == 1 && (entry.TeleportId != 0 || entry.SavepointId != 0) && entry.Spawn == null)
        {
            var prevWorldLoc = player.LastWorldLocation ?? ctx.State.LastWorldLocation;
            if (prevWorldLoc != null && prevWorldLoc.MapId != mapId)
            {
                ctx.State.LastWorldLocation = null;
                ctx.AfterCommit(() =>
                {
                    if (player.LastWorldLocation?.MapId != mapId)
                        player.LastWorldLocation = null;
                });
            }
        }
        ctx.AfterCommit(() =>
        {
            player.Profile = profile;
            player.CurrentMap = entry;
            player.PendingMap = null;
        });
        return entry;
    }
}
