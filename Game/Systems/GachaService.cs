using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;
using Code = Pb.Network.EnmTextCode;

namespace SilverPalace.Game.Systems;

public sealed class GachaService
{
    private const uint ThoughtFragmentId = 21100003; // 思维碎片
    private const uint ThoughtGritId = 21100006;     // 思维沙砾
    private const uint MaxDailyDraws = 9999u;
    private const int AddCharacter = 6;
    private const int AddMotive = 7;

    private readonly ITableManager _tables;
    private readonly QuestService _quests;
    private readonly CharacterService _characters;
    private readonly MotiveService _motives;
    private readonly GachaScheduleService _schedule;
    private readonly Dictionary<uint, List<(uint Trigger, List<(uint ItemId, uint Count)> Rewards)>> _rebatesByGroup = [];

    public GachaService(
        ITableManager tables,
        QuestService quests,
        CharacterService characters,
        MotiveService motives,
        GachaScheduleService schedule)
    {
        _tables = tables;
        _quests = quests;
        _characters = characters;
        _motives = motives;
        _schedule = schedule;

        LoadRebates(tables);
    }

    public SC_Get_Pool_Info GetPools(GameplayContext ctx, CS_Get_Pool_Info req)
    {
        var guideReady = !ctx.State.Characters.GuideDrawn && _quests.CanDrawGuide(ctx);
        return BuildPoolInfoResponse(ctx.State, req.PoolId, guideReady);
    }

    public SC_Get_Pool_Info BuildPoolInfoResponse(GameplayState state, IReadOnlyCollection<uint>? filter = null, bool guideReady = false)
    {
        var rsp = new SC_Get_Pool_Info
        {
            Result = 0,
            IsFirstGacha = !state.Characters.GuideDrawn,
            IsFirstMult = !state.Gacha.FirstMultiDone
        };
        var now = _schedule.Now;
        var hasFilter = filter is { Count: > 0 };

        foreach (var pool in _schedule.Pools.OrderBy(static p => p.Id))
        {
            if (hasFilter && !filter!.Contains(pool.Id)) continue;
            if (!_schedule.TryGetActiveWindow(pool.Id, now, out var window)) continue;

            uint ret;
            if (!state.Characters.GuideDrawn)
            {
                ret = pool.Id == _quests.GuidePoolId && guideReady ? 0u : 1u;
            }
            else
            {
                var poolState = state.Gacha.Pools.GetValueOrDefault(pool.Id);
                var exhausted = pool.MaxDrawCount > 0 && (poolState?.AccumulateDrawCount ?? 0u) >= pool.MaxDrawCount;
                if (exhausted && !hasFilter) continue;
                ret = exhausted ? 2u : 0u;
            }

            rsp.PoolInfo.Add(BuildPoolInfo(state, pool, window, now, ret));
        }

        return rsp;
    }

    public SC_Do_Gacha_Result Draw(GameplayContext ctx, CS_Do_Gacha req)
    {
        var now = _schedule.Now;
        if (!ctx.State.Characters.GuideDrawn)
            return DrawGuide(ctx, req, now);

        if (!_schedule.TryGetDefinition(req.PoolId, out var pool) ||
            !_schedule.TryGetActiveWindow(req.PoolId, now, out var window))
            throw new RuleViolation(Code.EnmTextGachaTimeErr);

        var poolState = GetOrCreatePoolState(ctx.State, pool.Id);
        var drawCount = req.IsMult ? 10u : 1u;

        if (pool.MaxDrawCount > 0 && poolState.AccumulateDrawCount + drawCount > pool.MaxDrawCount)
            throw new RuleViolation(Code.EnmTextGachaNewbieClosed);

        var cost = req.IsMult ? pool.MultCost : pool.SingleCost;
        if (cost == 0 || ctx.Count(pool.CurrencyId) < cost)
            throw new RuleViolation(Code.EnmTextGachaCostErr);

        ctx.Change(pool.CurrencyId, -(long)cost, (int)EnmItemReason.EnmItemChangeGachaCost);

        var pity = GetOrCreateTypePity(ctx.State, pool.GachaTypeShare);
        var awards = new List<PreciousAward>((int)drawCount);
        var bonusTotals = new Dictionary<uint, long>();

        for (uint i = 0; i < drawCount; i++)
        {
            var (itemId, rarity) = RollOne(pool, pity);
            poolState.AccumulateDrawCount++;

            var award = GrantDrawnItem(ctx, itemId, rarity, bonusTotals);
            awards.Add(award);
        }

        RecordDailyDraws(poolState, now, drawCount);

        foreach (var (itemId, count) in bonusTotals)
        {
            if (count > 0)
                ctx.Change(itemId, count, (int)EnmItemReason.EnmItemChangeGachaReward);
        }

        if (req.IsMult)
            ctx.State.Gacha.FirstMultiDone = true;

        var showNtf = new SC_Precious_Award_Show_Ntf { Source = EnmItemReason.EnmItemChangeGachaReward };
        showNtf.Items.AddRange(awards);
        ctx.Notify(Cmd.ScPreciousAwardShowNtf, showNtf);

        return new SC_Do_Gacha_Result
        {
            Result = 0,
            Cost = { new ItemIdCount { ItemId = pool.CurrencyId, Count = cost } },
            PoolInfo = { BuildPoolInfo(ctx.State, pool, window, now, ret: 0u) }
        };
    }

    private SC_Do_Gacha_Result DrawGuide(GameplayContext ctx, CS_Do_Gacha req, uint now)
    {
        if (req.PoolId != _quests.GuidePoolId || req.IsMult || !_quests.CanDrawGuide(ctx))
            throw new RuleViolation(Code.EnmTextGachaTaskGuideLocked);

        if (!_schedule.TryGetDefinition(req.PoolId, out var pool) ||
            (!_schedule.TryGetActiveWindow(req.PoolId, now, out var window) &&
             !_schedule.TryGetWindow(req.PoolId, out window)))
            throw new RuleViolation(Code.EnmTextGachaTimeErr);

        if (pool.SingleCost == 0 || ctx.Count(pool.CurrencyId) < pool.SingleCost)
            throw new RuleViolation(Code.EnmTextGachaCostErr);

        if (!_tables.TryGet<P_ItemTable>(_quests.GuideItemId, out var guideItem))
            throw new RuleViolation(Code.EnmTextGachaDropErr);

        ctx.Change(pool.CurrencyId, -(long)pool.SingleCost, (int)EnmItemReason.EnmItemChangeGachaCost);

        var guidePoolState = GetOrCreatePoolState(ctx.State, pool.Id);
        guidePoolState.AccumulateDrawCount++;
        RecordDailyDraws(guidePoolState, now, 1u);

        var guidePity = GetOrCreateTypePity(ctx.State, pool.GachaTypeShare);
        var guideRarity = guideItem.Rare >= 5 ? 5 : guideItem.Rare == 4 ? 4 : 3;
        guidePity.SsrPity = guideRarity >= 5 ? 0u : guidePity.SsrPity + 1;
        guidePity.SrPity = guideRarity >= 4 ? 0u : guidePity.SrPity + 1;

        var guideBonuses = new Dictionary<uint, long>();
        var guideAward = GrantDrawnItem(ctx, _quests.GuideItemId, guideRarity, guideBonuses);
        foreach (var (itemId, count) in guideBonuses)
        {
            if (count > 0)
                ctx.Change(itemId, count, (int)EnmItemReason.EnmItemChangeGachaReward);
        }

        ctx.Notify(Cmd.ScPreciousAwardShowNtf, new SC_Precious_Award_Show_Ntf
        {
            Source = EnmItemReason.EnmItemChangeGachaReward,
            Items = { guideAward }
        });

        _quests.CompleteGuideDraw(ctx);

        return new SC_Do_Gacha_Result
        {
            Result = 0,
            Cost = { new ItemIdCount { ItemId = pool.CurrencyId, Count = pool.SingleCost } },
            PoolInfo = { BuildPoolInfo(ctx.State, pool, window, now, ret: 0u) }
        };
    }

    public SC_Gacha_Rebate_Claim_Rsp ClaimRebate(GameplayContext ctx, CS_Gacha_Rebate_Claim_Req req)
    {
        if (req.CountTrigger == 0 ||
            !_schedule.TryGetDefinition(req.PoolId, out var pool) ||
            pool.RebateGroupId == 0 ||
            !_rebatesByGroup.TryGetValue(pool.RebateGroupId, out var groupTiers))
            throw new RuleViolation(Code.EnmTextGachaRebateErr);

        var poolState = GetOrCreatePoolState(ctx.State, pool.Id);
        if (poolState.AccumulateDrawCount < req.CountTrigger)
            throw new RuleViolation(Code.EnmTextGachaRebateErr);

        var matchingTiers = groupTiers
            .Where(t => t.Trigger <= req.CountTrigger && !poolState.ClaimedRebates.Contains(t.Trigger))
            .ToList();
        if (matchingTiers.Count == 0)
            throw new RuleViolation(Code.EnmTextGachaRebateErr);

        var granted = new List<(uint ItemId, uint Count)>();
        foreach (var (trigger, rewards) in matchingTiers)
        {
            poolState.ClaimedRebates.Add(trigger);
            foreach (var (itemId, count) in rewards)
            {
                if (!_characters.UnlockItem(ctx, itemId, count, EnmItemReason.EnmItemChangeGachaRebateReward) &&
                    !_motives.TryGrant(ctx, itemId, count, EnmItemReason.EnmItemChangeGachaRebateReward))
                    ctx.Change(itemId, count, (int)EnmItemReason.EnmItemChangeGachaRebateReward);
                granted.Add((itemId, count));
            }
        }
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeGachaRebateReward);
        return new SC_Gacha_Rebate_Claim_Rsp { Result = 0 };
    }

    public SC_Gacha_Self_Select_Claim_Rsp ClaimSelfSelect(GameplayContext ctx, CS_Gacha_Self_Select_Claim_Req req)
    {
        if (!_schedule.TryGetDefinition(req.PoolId, out var pool) || pool.TakeSelfSelectDraws == 0)
            throw new RuleViolation(Code.EnmTextGachaSelfSelectErr);

        var poolState = GetOrCreatePoolState(ctx.State, pool.Id);
        if (poolState.SelfSelectClaimed ||
            poolState.AccumulateDrawCount < pool.TakeSelfSelectDraws ||
            !pool.DetailSsrItemIds.Contains(req.SelectedItemId))
            throw new RuleViolation(Code.EnmTextGachaSelfSelectErr);

        if (!_tables.TryGet<P_ItemTable>(req.SelectedItemId, out var item))
            throw new RuleViolation(Code.EnmTextGachaSelfSelectErr);

        poolState.SelfSelectClaimed = true;
        PreciousAward award;
        if (item.UseType == AddCharacter && item.Param.Count == 1)
        {
            var charId = item.Param[0];
            var isNew = _characters.Unlock(ctx, charId);
            award = new PreciousAward { ItemId = req.SelectedItemId, IsNew = isNew };

            var prevCount = ctx.State.Gacha.CharacterObtainCounts.GetValueOrDefault(charId, isNew ? 0u : 1u);
            var nextCount = prevCount + 1;
            ctx.State.Gacha.CharacterObtainCounts[charId] = nextCount;

            if (!isNew)
            {
                if (nextCount <= 7)
                {
                    var awakenItemId = _tables.Get<P_CharacterTable>(charId).AwakenItemId;
                    if (awakenItemId != 0)
                    {
                        ctx.Change(awakenItemId, 1, (int)EnmItemReason.EnmItemChangeGachaSelfSelectReward);
                        award.RepeatConvert.Add(new ItemIdCount { ItemId = awakenItemId, Count = 1 });
                    }
                }
                else
                {
                    ctx.Change(ThoughtFragmentId, 40, (int)EnmItemReason.EnmItemChangeGachaSelfSelectReward);
                    award.RepeatConvert.Add(new ItemIdCount { ItemId = ThoughtFragmentId, Count = 40 });
                }
            }
        }
        else
        {
            var isNew = item.UseType == AddMotive && item.Param.Count == 1
                ? !ctx.State.Motives.Owned.Values.Any(m => m.MotiveId == item.Param[0])
                : true;
            if (!_motives.TryGrant(ctx, req.SelectedItemId, 1, EnmItemReason.EnmItemChangeGachaSelfSelectReward))
                ctx.Change(req.SelectedItemId, 1, (int)EnmItemReason.EnmItemChangeGachaSelfSelectReward);
            award = new PreciousAward { ItemId = req.SelectedItemId, IsNew = isNew };
        }

        ctx.Notify(Cmd.ScPreciousAwardShowNtf, new SC_Precious_Award_Show_Ntf
        {
            Source = EnmItemReason.EnmItemChangeGachaSelfSelectReward,
            Items = { award }
        });

        return new SC_Gacha_Self_Select_Claim_Rsp { Result = 0 };
    }

    private (uint ItemId, int Rarity) RollOne(GachaPoolDefinition pool, SavedGachaTypePity pity)
    {
        pity.SsrPity++;
        pity.SrPity++;
        pity.SrUpPity++;

        if (Diagnostics.Replay.ReplayRngContext.Current?.TryTakeGachaDrawItem(out var syncedItemId) == true &&
            syncedItemId != 0 && _tables.TryGet<P_ItemTable>(syncedItemId, out var syncedItem))
        {
            var rarity = syncedItem.Rare >= 5 ? 5 : syncedItem.Rare == 4 ? 4 : 3;
            if (rarity >= 5)
            {
                pity.SrPity = 0;
                if (pool.SsrUpHardPity > 0 && pool.UpFiveStarItemIds.Count > 0)
                {
                    if (pool.UpFiveStarItemIds.Contains(syncedItemId))
                    {
                        pity.SsrPity = 0;
                        pity.GuaranteedUp = false;
                    }
                }
                else
                {
                    pity.SsrPity = 0;
                }
            }
            else if (rarity == 4)
            {
                pity.SrPity = 0;
                if (pool.UpFourStarItemIds.Contains(syncedItemId))
                    pity.SrUpPity = 0;
            }
            return (syncedItemId, rarity);
        }

        var isLimitedUp = pool.SsrUpHardPity > 0 && pool.UpFiveStarItemIds.Count > 0;
        var hardPity = isLimitedUp ? pool.SsrUpHardPity : pool.SsrHardPity;
        var ssrRate = ComputeSsrRate(pity.SsrPity, pool.SsrSoftPity, hardPity);
        var roll = Random.Shared.NextDouble();

        if (isLimitedUp)
        {
            if (pity.SsrPity >= hardPity)
            {
                pity.SsrPity = 0;
                pity.SrPity = 0;
                pity.GuaranteedUp = false;
                return (PickRandom(pool.UpFiveStarItemIds), 5);
            }

            if (roll < ssrRate)
            {
                pity.SrPity = 0;
                if (Random.Shared.Next(2) == 0)
                {
                    pity.SsrPity = 0;
                    pity.GuaranteedUp = false;
                    return (PickRandom(pool.UpFiveStarItemIds), 5);
                }

                var offBanner = pool.DetailSsrItemIds.Where(id => !pool.UpFiveStarItemIds.Contains(id)).ToList();
                if (offBanner.Count > 0)
                    return (PickRandom(offBanner), 5);

                pity.SsrPity = 0;
                pity.GuaranteedUp = false;
                return (PickRandom(pool.UpFiveStarItemIds), 5);
            }
        }
        else if (roll < ssrRate || pity.SsrPity >= hardPity)
        {
            pity.SsrPity = 0;
            pity.SrPity = 0;
            return (PickStandardSsr(pool), 5);
        }

        var forceSrUp = pool.UpFourStarItemIds.Count > 0 && pity.SrUpPity >= 20;
        if (forceSrUp || pity.SrPity >= 10 || roll < ssrRate + 0.06)
        {
            pity.SrPity = 0;
            return (PickSr(pool, pity, forceSrUp), 4);
        }

        return (PickR(pool), 3);
    }

    private static double ComputeSsrRate(uint currentPity, uint softPity, uint hardPity)
    {
        if (currentPity >= hardPity) return 1.0;
        const double baseRate = 0.008;
        if (currentPity <= softPity) return baseRate;
        var steps = Math.Max(1u, hardPity - softPity);
        var progress = currentPity - softPity;
        return Math.Min(1.0, baseRate + (1.0 - baseRate) * progress / steps);
    }

    private static uint PickStandardSsr(GachaPoolDefinition pool)
    {
        if (pool.DetailSsrItemIds.Count > 0)
            return PickRandom(pool.DetailSsrItemIds);
        throw new RuleViolation(Code.EnmTextGachaDropErr);
    }

    private static uint PickSr(GachaPoolDefinition pool, SavedGachaTypePity pity, bool forceUp)
    {
        if (pool.UpFourStarItemIds.Count > 0)
        {
            if (forceUp || Random.Shared.Next(2) == 0)
            {
                pity.SrUpPity = 0;
                return PickRandom(pool.UpFourStarItemIds);
            }

            var offBanner = pool.DetailSrItemIds.Where(id => !pool.UpFourStarItemIds.Contains(id)).ToList();
            if (offBanner.Count > 0)
                return PickRandom(offBanner);
        }
        if (pool.DetailSrItemIds.Count > 0)
            return PickRandom(pool.DetailSrItemIds);
        if (pool.DetailRItemIds.Count > 0)
            return PickRandom(pool.DetailRItemIds);
        throw new RuleViolation(Code.EnmTextGachaDropErr);
    }

    private static uint PickR(GachaPoolDefinition pool)
    {
        if (pool.DetailRItemIds.Count > 0)
            return PickRandom(pool.DetailRItemIds);
        if (pool.DetailSrItemIds.Count > 0)
            return PickRandom(pool.DetailSrItemIds);
        throw new RuleViolation(Code.EnmTextGachaDropErr);
    }

    private static uint PickRandom(IReadOnlyList<uint> items) =>
        items[Random.Shared.Next(items.Count)];

    private PreciousAward GrantDrawnItem(GameplayContext ctx, uint itemId, int rarity, Dictionary<uint, long> bonusTotals)
    {
        if (!_tables.TryGet<P_ItemTable>(itemId, out var item))
            throw new RuleViolation(Code.EnmTextGachaDropErr);

        var award = new PreciousAward { ItemId = itemId };
        if (item.UseType == AddCharacter && item.Param.Count == 1)
        {
            var charId = item.Param[0];
            var isNew = _characters.Unlock(ctx, charId);
            award.IsNew = isNew;

            var prevCount = ctx.State.Gacha.CharacterObtainCounts.GetValueOrDefault(charId, isNew ? 0u : 1u);
            var nextCount = prevCount + 1;
            ctx.State.Gacha.CharacterObtainCounts[charId] = nextCount;

            if (isNew)
            {
                if (rarity >= 4)
                {
                    var fragCount = rarity >= 5 ? 15u : 3u;
                    AddBonus(bonusTotals, ThoughtFragmentId, fragCount);
                    award.ExtraItems.Add(new ItemIdCount { ItemId = ThoughtFragmentId, Count = fragCount });
                }
            }
            else if (nextCount <= 7)
            {
                var awakenItemId = _tables.Get<P_CharacterTable>(charId).AwakenItemId;
                if (awakenItemId != 0)
                {
                    AddBonus(bonusTotals, awakenItemId, 1);
                    award.RepeatConvert.Add(new ItemIdCount { ItemId = awakenItemId, Count = 1 });
                }
                var fragCount = rarity >= 5 ? 15u : 3u;
                AddBonus(bonusTotals, ThoughtFragmentId, fragCount);
                award.ExtraItems.Add(new ItemIdCount { ItemId = ThoughtFragmentId, Count = fragCount });
            }
            else
            {
                var overflowFrag = rarity >= 5 ? 40u : 8u;
                AddBonus(bonusTotals, ThoughtFragmentId, overflowFrag);
                award.RepeatConvert.Add(new ItemIdCount { ItemId = ThoughtFragmentId, Count = overflowFrag });
            }
            return award;
        }

        if (item.UseType == AddMotive && item.Param.Count == 1)
        {
            var motiveId = item.Param[0];
            var isNew = !ctx.State.Motives.Owned.Values.Any(m => m.MotiveId == motiveId);
            award.IsNew = isNew;
            _motives.TryGrant(ctx, itemId, 1, EnmItemReason.EnmItemChangeGachaReward);

            var (bonusId, bonusCount) = rarity switch
            {
                >= 5 => (ThoughtFragmentId, 15u),
                4 => (ThoughtFragmentId, 3u),
                _ => (ThoughtGritId, 15u)
            };
            AddBonus(bonusTotals, bonusId, bonusCount);
            award.ExtraItems.Add(new ItemIdCount { ItemId = bonusId, Count = bonusCount });
            return award;
        }

        ctx.Change(itemId, 1, (int)EnmItemReason.EnmItemChangeGachaReward);
        award.IsNew = true;
        return award;
    }

    private static GachaPoolInfo BuildPoolInfo(GameplayState state, GachaPoolDefinition pool, ScheduleWindow window, uint now, uint ret)
    {
        var poolState = state.Gacha.Pools.GetValueOrDefault(pool.Id);
        var pity = state.Gacha.TypePity.GetValueOrDefault(pool.GachaTypeShare);
        var ssrPity = pity?.SsrPity ?? 0u;
        uint ssrLeft;
        uint upLeft;
        if (pool.SsrUpHardPity > 0)
        {
            var left = pool.SsrUpHardPity > ssrPity ? pool.SsrUpHardPity - ssrPity : 1u;
            ssrLeft = left;
            upLeft = left;
        }
        else
        {
            ssrLeft = pool.SsrHardPity > ssrPity ? pool.SsrHardPity - ssrPity : 1u;
            upLeft = 0u;
        }

        var day = GameDayNumber(now);
        var usedToday = poolState is not null && poolState.DailyDrawDay == day ? poolState.DailyDrawsUsed : 0u;
        var dailyLimitLeft = MaxDailyDraws > usedToday ? MaxDailyDraws - usedToday : 0u;

        var wirePermanent = pool.PermanentByDefault && window.EndTime >= ScheduleDefaults.PermanentThresholdUnix;
        var info = new GachaPoolInfo
        {
            Ret = ret,
            PoolId = pool.Id,
            ActivityId = pool.Id,
            CurrencyId = { pool.CurrencyId },
            SingleCost = pool.SingleCost,
            MultCost = pool.MultCost,
            StartTime = wirePermanent ? 0UL : (ulong)window.StartTime,
            EndTime = wirePermanent ? 0UL : (ulong)window.EndTime,
            DailyDrawLimit = dailyLimitLeft,
            SsrTriggerLeftDraw = ssrLeft,
            SsrupTriggerLeftDraw = upLeft,
            MaxDrawCount = pool.MaxDrawCount,
            TakeRebateMaxDraws = poolState?.ClaimedRebates is { Count: > 0 } cr ? cr.Max() : 0u,
            TakeSelfSelectDraws = pool.TakeSelfSelectDraws,
            IsTakeSelfSelectReward = poolState?.SelfSelectClaimed ?? false,
            AccumulateDrawCount = poolState?.AccumulateDrawCount ?? 0u
        };
        if (pool.TakeSelfSelectDraws > 0)
            info.SelfSelectItemList.Add(pool.DetailSsrItemIds);
        return info;
    }

    // Beijing UTC+8 with 04:00 daily reset => UTC+4 (+14400 seconds).
    private static int GameDayNumber(uint unixSeconds) =>
        (int)(((long)unixSeconds + 4 * 3600) / 86400);

    private static void RecordDailyDraws(SavedGachaPoolState poolState, uint now, uint count)
    {
        var day = GameDayNumber(now);
        if (poolState.DailyDrawDay != day)
        {
            poolState.DailyDrawDay = day;
            poolState.DailyDrawsUsed = 0;
        }
        poolState.DailyDrawsUsed += count;
    }

    private static SavedGachaPoolState GetOrCreatePoolState(GameplayState state, uint poolId)
    {
        if (!state.Gacha.Pools.TryGetValue(poolId, out var ps))
            state.Gacha.Pools[poolId] = ps = new SavedGachaPoolState();
        return ps;
    }

    private static SavedGachaTypePity GetOrCreateTypePity(GameplayState state, uint typeShare)
    {
        if (!state.Gacha.TypePity.TryGetValue(typeShare, out var tp))
            state.Gacha.TypePity[typeShare] = tp = new SavedGachaTypePity();
        return tp;
    }

    private static void AddBonus(Dictionary<uint, long> totals, uint itemId, long count) =>
        totals[itemId] = totals.GetValueOrDefault(itemId) + count;

    private void LoadRebates(ITableManager tables)
    {
        if (!tables.TryGet("C_GachaRebateTable", out var table)) return;
        foreach (var row in table.Rows)
        {
            var groupId = row.TryGet<uint>("GroupId", out var g) ? g : 0u;
            var trigger = row.TryGet<uint>("CountTrigger", out var t) ? t : 0u;
            if (groupId == 0 || trigger == 0) continue;

            var itemIds = row.TryGet<IReadOnlyList<uint>>("TriggerRewardItemid", out var ids) ? ids : null;
            var itemCounts = row.TryGet<IReadOnlyList<uint>>("TriggerRewardItemCount", out var cnts) ? cnts : null;
            if (itemIds is null || itemCounts is null) continue;

            var rewards = new List<(uint ItemId, uint Count)>();
            var len = Math.Min(itemIds.Count, itemCounts.Count);
            for (var i = 0; i < len; i++)
            {
                if (itemIds[i] != 0 && itemCounts[i] != 0)
                    rewards.Add((itemIds[i], itemCounts[i]));
            }
            if (rewards.Count == 0) continue;

            if (!_rebatesByGroup.TryGetValue(groupId, out var list))
                _rebatesByGroup[groupId] = list = [];
            list.Add((trigger, rewards));
        }

        foreach (var list in _rebatesByGroup.Values)
            list.Sort(static (a, b) => a.Trigger.CompareTo(b.Trigger));
    }
}
