using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Systems;

public sealed class DropService
{
    private const uint TeamExpItemId = 770004;
    private readonly ITableManager _tables;
    private readonly CharacterService _characters;
    private readonly MotiveService _motives;
    private readonly ILookup<uint, S_DropTable> _dropsById;
    private readonly ILookup<uint, S_DropTable> _dropsByGroupId;
    private readonly ILookup<uint, P_CollectionDropTable> _collectionDropsById;

    public DropService(ITableManager tables, CharacterService characters, MotiveService motives)
    {
        _tables = tables;
        _characters = characters;
        _motives = motives;

        var sDrops = tables.TryGet("S_DropTable", out _)
            ? tables.Rows<S_DropTable>()
            : Array.Empty<S_DropTable>();
        _dropsById = sDrops.Where(static r => r.DropID != 0).ToLookup(static r => r.DropID);
        _dropsByGroupId = sDrops.Where(static r => r.GroupID != 0).ToLookup(static r => r.GroupID);

        var cDrops = tables.TryGet("P_CollectionDropTable", out _)
            ? tables.Rows<P_CollectionDropTable>()
            : Array.Empty<P_CollectionDropTable>();
        _collectionDropsById = cDrops.Where(static r => r.CollectionDropID != 0).ToLookup(static r => r.CollectionDropID);
    }

    public Func<GameplayContext, uint, long, EnmItemReason, bool>? TryGrantEquipment { get; set; }

    public void GrantItem(GameplayContext ctx, uint itemId, long count, EnmItemReason reason)
    {
        if (itemId == 0 || count <= 0) return;
        if (itemId == TeamExpItemId)
        {
            AddTeamExp(ctx, checked((uint)count));
            return;
        }
        if (!_characters.UnlockItem(ctx, itemId, count, reason) &&
            !_motives.TryGrant(ctx, itemId, count, reason) &&
            TryGrantEquipment?.Invoke(ctx, itemId, count, reason) != true)
        {
            ctx.Change(itemId, count, (int)reason);
        }
    }

    public void AddTeamExp(GameplayContext ctx, uint amount)
    {
        var state = ctx.State;
        var before = state.Levels();
        if (amount > 0) state.TeamExp = checked(state.TeamExp + amount);
        ApplyTeamLevelUps(state);
        if (!before.Equals(state.Levels()))
            ctx.Notify(Cmd.ScPlayerLevelDataNtf,
                new SC_Player_Level_Data_Ntf { BeforeList = before, UpdateList = state.Levels() });
    }

    public void ApplyTeamLevelUps(GameplayState state)
    {
        while (_tables.TryGet<P_TeamLevelTable>(state.TeamLevel, out var level))
        {
            if (_tables.TryGet<P_WorldLevelTable>(state.WorldLevel + 1, out var next) &&
                state.TeamLevel >= next.RequireTeamLevel && state.Quests.Finished.Contains(new(1, next.RequestTaskId)))
                state.WorldLevel++;
            if (state.TeamLevel >= _tables.Get<P_WorldLevelTable>(state.WorldLevel).MaxTeamLevel ||
                level.RequireTeamExp == 0 || state.TeamExp < level.RequireTeamExp)
            {
                if (level.MaximumExp != 0) state.TeamExp = Math.Min(state.TeamExp, level.MaximumExp);
                break;
            }
            state.TeamExp -= level.RequireTeamExp;
            state.TeamLevel++;
        }
    }

    public static void PushAwardShow(GameplayContext ctx, IEnumerable<(uint ItemId, uint Count)> items,
        EnmItemReason source, EnmAwardShowType showType = EnmAwardShowType.EnmAstLeftDown)
    {
        var order = new List<uint>();
        var totals = new Dictionary<uint, ulong>();
        foreach (var (itemId, count) in items)
        {
            if (itemId == 0 || itemId == TeamExpItemId || count == 0) continue;
            if (!totals.ContainsKey(itemId))
            {
                order.Add(itemId);
                totals[itemId] = count;
            }
            else
            {
                totals[itemId] += count;
            }
        }
        if (order.Count == 0) return;
        var ntf = new SC_Award_Show_Ntf { Type = showType, Source = source };
        foreach (var itemId in order)
            ntf.Items.Add(new ShowAwardInfo
            {
                ItemId = itemId,
                ItemCount = totals[itemId] > uint.MaxValue ? uint.MaxValue : (uint)totals[itemId]
            });
        ctx.Notify(Cmd.ScAwardShowNtf, ntf);
    }

    public List<(uint ItemId, uint Count)> ResolveDrop(uint dropId, int depth = 0)
    {
        var result = new List<(uint ItemId, uint Count)>();
        if (dropId == 0 || depth > 3) return result;

        if (_tables.TryGet<P_DropTable_System>(dropId, out var sysDrop))
        {
            AppendFixedDrops(sysDrop.FixedDrop, result);
            RollDropGroups(sysDrop.DropGroupID, result);
            foreach (var subId in sysDrop.SubDrops)
                AppendSubDrop(subId, result);
        }
        else if (_tables.TryGet<P_DropTable>(dropId, out var worldDrop))
        {
            AppendFixedDrops(worldDrop.FixedDrop, result);
            RollDropGroups(worldDrop.DropGroupID, result);
            foreach (var subId in worldDrop.SubDrops)
                AppendSubDrop(subId, result);
        }

        var directRows = _dropsById[dropId];
        if (directRows.Any())
        {
            foreach (var group in directRows.GroupBy(static r => r.GroupID))
            {
                if (group.Key == 0)
                {
                    foreach (var row in group)
                    {
                        if (row.ItemID == 0 || row.ItemCount == 0) continue;
                        if (row.Odds >= 10000 || (row.Odds > 0 && Random.Shared.Next(10000) < row.Odds))
                            result.Add((row.ItemID, row.ItemCount));
                    }
                }
                else
                {
                    PickWeightedDropRow(group, result);
                }
            }
        }

        return result;
    }

    public List<uint> RollCollectionDropTemplates(uint collectionDropId)
    {
        var result = new List<uint>();
        if (collectionDropId == 0) return result;
        var rows = _collectionDropsById[collectionDropId];
        foreach (var group in rows.GroupBy(static r => r.GroupID))
        {
            var candidates = group.Where(static r => r.CollectionID != 0 && r.Weight > 0).ToList();
            if (candidates.Count == 0) continue;
            var totalWeight = candidates.Sum(static r => (long)r.Weight);
            var roll = Random.Shared.NextInt64(totalWeight);
            long acc = 0;
            P_CollectionDropTable chosen = candidates[^1];
            foreach (var c in candidates)
            {
                acc += c.Weight;
                if (roll < acc)
                {
                    chosen = c;
                    break;
                }
            }
            result.Add(chosen.CollectionID);
        }
        return result;
    }

    public List<(uint ItemId, uint Count)> ResolveCollectionTemplate(P_CollectionTable tpl, int depth = 0)
    {
        var result = new List<(uint ItemId, uint Count)>();
        if (depth > 3) return result;

        foreach (var did in tpl.DropID)
        {
            if (did != 0)
                result.AddRange(ResolveDrop(did, depth + 1));
        }

        if (tpl.DropCoreCollectionID != 0 &&
            _tables.TryGet<P_ItemTable>(tpl.DropCoreCollectionID, out _) &&
            result.All(x => x.ItemId != tpl.DropCoreCollectionID))
        {
            result.Add((tpl.DropCoreCollectionID, 1));
        }

        return result;
    }

    public static List<(uint ItemId, uint Count)> ParseItemPairs(IEnumerable<ByteString> entries, char separator = '=')
    {
        var result = new List<(uint ItemId, uint Count)>();
        foreach (var entry in entries)
        {
            if (entry.IsEmpty) continue;
            var text = entry.ToStringUtf8().Trim();
            var idx = text.IndexOf(separator);
            if (idx <= 0) continue;
            if (uint.TryParse(text[..idx].Trim(), out var id) && id != 0 &&
                uint.TryParse(text[(idx + 1)..].Trim(), out var count) && count != 0)
            {
                result.Add((id, count));
            }
        }
        return result;
    }

    private void AppendFixedDrops(IEnumerable<ByteString> entries, List<(uint ItemId, uint Count)> target)
    {
        target.AddRange(ParseItemPairs(entries, '='));
    }

    private void AppendSubDrop(uint subId, List<(uint ItemId, uint Count)> target)
    {
        if (subId == 0) return;
        if (_tables.TryGet<P_SubDropTable_System>(subId, out var sysSub))
        {
            AppendFixedDrops(sysSub.FixedDrop, target);
            RollDropGroups(sysSub.DropGroupID, target);
        }
        else if (_tables.TryGet<P_SubDropTable>(subId, out var worldSub))
        {
            AppendFixedDrops(worldSub.FixedDrop, target);
            RollDropGroups(worldSub.DropGroupID, target);
        }
    }

    private void RollDropGroups(IEnumerable<uint> groupIds, List<(uint ItemId, uint Count)> target)
    {
        foreach (var gid in groupIds)
        {
            if (gid == 0) continue;
            PickWeightedDropRow(_dropsByGroupId[gid], target);
        }
    }

    private static void PickWeightedDropRow(IEnumerable<S_DropTable> group, List<(uint ItemId, uint Count)> target)
    {
        var candidates = new List<(S_DropTable Row, long Weight)>();
        long total = 0;
        foreach (var row in group)
        {
            if (row.ItemID == 0 || row.ItemCount == 0) continue;
            long weight = row.Weight > 0 ? row.Weight : row.Odds;
            if (weight <= 0) continue;
            candidates.Add((row, weight));
            total += weight;
        }
        if (total <= 0) return;
        var roll = Random.Shared.NextInt64(total);
        long acc = 0;
        foreach (var (row, weight) in candidates)
        {
            acc += weight;
            if (roll < acc)
            {
                target.Add((row.ItemID, row.ItemCount));
                return;
            }
        }
    }
}
