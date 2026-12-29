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
    ulong SavepointId = 0, ulong TeleportId = 0, bool UseWorldSavepoint = false)
{
    public EnmBornPosType Born => Spawn != null ? EnmBornPosType.EnmBornPosition :
        TeleportId != 0 ? EnmBornPosType.EnmBornTeleport :
        (SavepointId != 0 || UseWorldSavepoint) ? EnmBornPosType.EnmBornSavePoint :
        EnmBornPosType.EnmBornDefaultPos;
    public Vector3Int? Location => Vector(Spawn?.Position);
    public Vector3Int? Rotation => Vector(Spawn?.Rotation);
    private static Vector3Int? Vector(int[]? values) => values == null ? null :
        new Vector3Int { X = values[0], Y = values[1], Z = values[2] };
}

public sealed class MapService(ITableManager tables)
{
    public const uint DefaultTeleportTemplateId = 241406002;
    private readonly HashSet<uint> _defaultSavepointWorlds = BuildDefaultSavepointWorlds(tables);

    private static HashSet<uint> BuildDefaultSavepointWorlds(ITableManager tables)
    {
        var worlds = new HashSet<uint>();
        foreach (var npc in tables.Rows<P_FunctionalNPCTable>())
        {
            if (npc.Type != 101) continue;
            if (!tables.TryGet<P_SavePointTemplateTable>(npc.TemplateID, out var tpl) || !tpl.BDefault) continue;
            if (tables.TryGet<P_MapDataTable>(npc.MapID, out var map) && map.BClientOnly == 0)
                worlds.Add(map.WorldID);
        }
        return worlds;
    }

    internal static P_MapDataTable? SavepointMap(ITableManager tables, ulong id) =>
        tables.TryGet<P_FunctionalNPCTable>(id, out var point) && point.Type == 101 &&
        tables.TryGet<P_SavePointTemplateTable>(point.TemplateID, out _) &&
        tables.TryGet<P_MapDataTable>(point.MapID, out var map) && map.BClientOnly == 0 ? map : null;

    internal static bool IsDefaultSavepoint(ITableManager tables, ulong id) =>
        tables.TryGet<P_FunctionalNPCTable>(id, out var point) && point.Type == 101 &&
        tables.TryGet<P_SavePointTemplateTable>(point.TemplateID, out var tpl) && tpl.BDefault;

    internal static P_MapDataTable? TeleportMap(ITableManager tables, ulong id, out bool isDefault)
    {
        isDefault = false;
        if (!tables.TryGet<P_FunctionalNPCTable>(id, out var point) || point.Type != 106)
        {
            if (!tables.TryGet("P_FunctionalNPCTable_Main", out var mainTable) ||
                mainTable.Row(id) is not { } mainRow ||
                !mainRow.TryGet<int>("Type", out var mainType) || mainType != 106 ||
                !mainRow.TryGet<ulong>("MapID", out var mainMapId) ||
                !mainRow.TryGet<ulong>("TemplateID", out var mainTemplateId))
                return null;
            if (!tables.TryGet<P_MapDataTable>(mainMapId, out var mainMap) || mainMap.BClientOnly != 0) return null;
            isDefault = mainTemplateId == DefaultTeleportTemplateId;
            return mainMap;
        }
        if (!tables.TryGet<P_MapDataTable>(point.MapID, out var map) || map.BClientOnly != 0) return null;
        isDefault = point.TemplateID == DefaultTeleportTemplateId;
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
        if (spawn == null && teleport == 0 && savepoint == 0 && Available(ctx.State.CurrentSavepoint))
            savepoint = ctx.State.CurrentSavepoint;
        var useWorldSavepoint = spawn == null && teleport == 0 &&
            (savepoint != 0 || _defaultSavepointWorlds.Contains(row.WorldID) ||
             ctx.State.UnlockedSavepoints.Any(id => SavepointMap(tables, id)?.WorldID == row.WorldID));
        var entry = new MapEntry(mapId, row.WorldType, row.WorldID, spawn, savepoint, teleport, useWorldSavepoint);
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
        ctx.AfterCommit(() =>
        {
            player.Profile = profile;
            player.CurrentMap = entry;
            player.PendingMap = null;
        });
        return entry;
    }
}
