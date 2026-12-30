using System.Globalization;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Systems;

public sealed class ProgressionSystemsService
{
    private const uint IntelCoinItemId = 21100008;
    private const uint TeamExpItemId = 770004;
    private const uint DefaultStaminaMax = 240;
    private const uint DefaultBlindboxMoneyId = 21100012;

    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly RegionProgressService _regions;
    private readonly ActivityScheduleService _activitySchedule;
    private readonly TimeProvider _clock;
    private readonly GlobalEventEvaluator _evaluator;
    private readonly uint _blindboxMoneyId;
    private readonly uint _activityUiFeatureId;
    private readonly uint _dailyInviteLimit;
    private readonly uint _dailyGiftTotalLimit;
    private readonly Dictionary<uint, uint> _coupleActionMemoirPhoto = [];
    private readonly Dictionary<uint, uint> _moneyTypeToItemId = [];
    private long _nextDungeonPlayId;

    public Func<GameplayContext, Quests.QuestKey, bool>? StartQuest { get; set; }
    public Action<GameplayContext>? NotifyExternalQuestEvent { get; set; }
    public Action<GameplayContext, ulong>? ActivateDungeonTeam { get; set; }

    public ProgressionSystemsService(
        ITableManager tables,
        DropService drops,
        RegionProgressService regions,
        ActivityScheduleService activitySchedule,
        TimeProvider clock,
        GlobalEventEvaluator? evaluator = null)
    {
        _tables = tables;
        _drops = drops;
        _regions = regions;
        _activitySchedule = activitySchedule;
        _clock = clock;
        _evaluator = evaluator ?? new GlobalEventEvaluator(tables);
        _nextDungeonPlayId = (_clock.GetUtcNow().ToUnixTimeMilliseconds() << 8) | 1L;

        if (tables.TryGet("P_MoneyTable", out _))
        {
            foreach (var row in tables.Rows<P_MoneyTable>())
                if (row.MoneyType > 0 && row.ItemID != 0)
                    _moneyTypeToItemId[(uint)row.MoneyType] = row.ItemID;
        }

        var moneyId = DefaultBlindboxMoneyId;
        if (tables.TryGet("P_BlindBoxConstTable", out _))
        {
            foreach (var row in tables.Rows("P_BlindBoxConstTable"))
            {
                var key = row.Has("Key") ? row.GetText("Key") : "";
                var val = row.Has("Value") ? row.GetText("Value") : "";
                if (string.Equals(key, "BlindBoxMoneyId", StringComparison.OrdinalIgnoreCase) &&
                    uint.TryParse(val.Trim(), out var parsed) && parsed != 0)
                {
                    moneyId = parsed;
                    break;
                }
            }
        }
        _blindboxMoneyId = moneyId;
        _activityUiFeatureId = ResolveActivityUiFeatureId(tables);

        uint inviteLimit = 3, giftTotal = 12;
        if (tables.TryGet("P_AffinityCommon", out _))
        {
            foreach (var row in tables.Rows<P_AffinityCommon>())
            {
                if (row.Key == 1 && row.Value > 0) inviteLimit = row.Value;
                else if (row.Key == 2 && row.Value > 0) giftTotal = row.Value;
            }
        }
        _dailyInviteLimit = inviteLimit;
        _dailyGiftTotalLimit = giftTotal;

        if (tables.TryGet("P_AffinityInteractionReward", out _))
        {
            foreach (var row in tables.Rows<P_AffinityInteractionReward>())
            {
                if (row.CoupleActionID != 0 && row.MemoirPhotoID != 0)
                    _coupleActionMemoirPhoto[row.CoupleActionID] = row.MemoirPhotoID;
            }
        }
    }

    public void OnQuestProgress(GameplayContext ctx, Quests.QuestKey key, ulong stepId, bool finished)
    {
        if (Diagnostics.Replay.ReplayRngContext.Current != null) return;
        SyncNewbieProgress(ctx);
        SyncAchievements(ctx);
        SyncLetters(ctx, push: true);
    }

    public bool EnsureAffinityDailyReset(GameplayState state)
    {
        var day = (int)((_clock.GetUtcNow().ToUnixTimeSeconds() + 28800L) / 86400L);
        if (state.LastAffinityResetDay == 0)
        {
            state.LastAffinityResetDay = day;
            if (state.DailyInviteRemainingCnt == 0)
                state.DailyInviteRemainingCnt = _dailyInviteLimit;
            return true;
        }
        if (day <= state.LastAffinityResetDay) return false;
        state.LastAffinityResetDay = day;
        state.DailyInviteRemainingCnt = _dailyInviteLimit;
        state.TotalRemainingDayGiftCnt = _dailyGiftTotalLimit;
        foreach (var info in state.Affinities.Values)
        {
            info.RemainingDayGiftCnt = 3;
            info.TotalCompanionDays++;
        }
        return true;
    }

    private static uint ResolveActivityUiFeatureId(ITableManager tables)
    {
        uint sysFuncType = 0;
        if (tables.TryGet("C_SystemIDTable", out var sysTable))
        {
            foreach (var row in sysTable.Rows)
            {
                if (row.Has("SubModuleName") &&
                    string.Equals(row.GetText("SubModuleName"), "ActivityUI", StringComparison.OrdinalIgnoreCase))
                {
                    sysFuncType = row.TryGet<uint>("SystemFunctionType", out var u) ? u :
                        row.TryGet<int>("SystemFunctionType", out var i) && i >= 0 ? (uint)i : 0u;
                    break;
                }
            }
        }
        if (sysFuncType != 0 && tables.TryGet("P_UnlockFeatureTable", out _))
        {
            foreach (var row in tables.Rows<P_UnlockFeatureTable>())
            {
                if (row.ClientSystemType == sysFuncType)
                    return row.ID;
            }
        }
        return 0;
    }

    private uint NowUnix()
    {
        var s = _clock.GetUtcNow().ToUnixTimeSeconds();
        return s <= 0 ? 0u : s >= uint.MaxValue ? uint.MaxValue : (uint)s;
    }

    private uint MaxStamina()
    {
        if (_tables.TryGet<P_ServerGlobalConfig>(3, out var row) &&
            decimal.TryParse(row.Value.ToStringUtf8(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
            val > 0)
            return checked((uint)val);
        return DefaultStaminaMax;
    }

    public static List<(uint ItemId, uint Count)> ParseItemPairs(IEnumerable<ByteString> entries)
    {
        var result = new List<(uint ItemId, uint Count)>();
        foreach (var entry in entries)
        {
            if (entry.IsEmpty) continue;
            var text = entry.ToStringUtf8().Trim();
            if (string.IsNullOrEmpty(text)) continue;
            var parts = text.Split(['#', '=', ':'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i + 1 < parts.Length; i += 2)
            {
                if (uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var itemId) &&
                    uint.TryParse(parts[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
                    itemId != 0 && count != 0)
                    result.Add((itemId, count));
            }
        }
        return result;
    }

    // -------------------------------------------------------------------------
    // Urban Memory (10810, 10812)
    // -------------------------------------------------------------------------

    public SC_Urban_Memory_Get_Data GetUrbanMemoryData(GameplayContext ctx)
    {
        var rsp = new SC_Urban_Memory_Get_Data();
        var ids = ctx.State.UrbanMemories.Count > 0
            ? ctx.State.UrbanMemories.Keys.Order().ToList()
            : [1001u];
        foreach (var id in ids)
        {
            var saved = ctx.State.UrbanMemories.GetValueOrDefault(id);
            rsp.UrbanMemoryList.Add(new UrbanMemoryInfo
            {
                UrbanMemoryId = id,
                Level = saved?.Level ?? 0,
                Experience = saved?.Exp ?? 0
            });
        }
        foreach (var obsId in ctx.State.ObservedCollections.Order())
        {
            rsp.ObserveCollectionList.Add(new ObserveCollectionInfo
            {
                ObserveCfgId = obsId,
                ObserveState = EnmObserveCollectibleState.EnmOcsFullyObserved
            });
        }
        return rsp;
    }

    public SC_Urban_Memory_Observe_Response ObserveUrbanMemory(GameplayContext ctx, CS_Urban_Memory_Observe_Request req)
    {
        if (!_tables.TryGet<P_ObserveCollectionTable>(req.ObserveCfgId, out var row))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);

        if (!ctx.State.ObservedCollections.Add(req.ObserveCfgId))
            throw new RuleViolation(EnmTextCode.EnmTextUrbanMemoryAlreadyObserved);

        var rewards = ParseItemPairs(row.RewardItem);
        ulong intelCoinDelta = 0;
        foreach (var (itemId, count) in rewards)
        {
            _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeUrbanMemoryObserveReward);
            if (itemId == IntelCoinItemId) intelCoinDelta += count;
        }
        DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeUrbanMemoryObserveReward);
        if (intelCoinDelta > 0)
        {
            ctx.State.TotalIntelCoinEarned += intelCoinDelta;
            ctx.Notify(Cmd.ScIntelCoinEarnedNtf, new SC_Intel_Coin_Earned_Ntf
            {
                TotalIntelCoinEarned = ctx.State.TotalIntelCoinEarned
            });
        }
        _regions.OnObserveCompleted(ctx, req.ObserveCfgId);

        return new SC_Urban_Memory_Observe_Response
        {
            Result = 0,
            ObserveCfgId = req.ObserveCfgId,
            ObserveState = EnmObserveCollectibleState.EnmOcsFullyObserved
        };
    }

    // -------------------------------------------------------------------------
    // Newbie Journey (10850, 10853, 10855)
    // -------------------------------------------------------------------------

    public SC_Newbie_Get_Data_Response GetNewbieData(GameplayContext ctx)
    {
        var rsp = new SC_Newbie_Get_Data_Response();
        var state = ctx.State;
        var newbiesByStage = new Dictionary<uint, List<P_NewbieTable>>();
        if (_tables.TryGet("P_NewbieTable", out _))
        {
            foreach (var row in _tables.Rows<P_NewbieTable>().OrderBy(static r => r.ID))
            {
                var progress = EvaluateNewbieProgress(state, row);
                var finished = row.NeedCount == 0 || progress >= row.NeedCount;
                var rewarded = state.ClaimedNewbieIds.Contains(row.ID);
                if (rewarded)
                {
                    progress = Math.Max(progress, row.NeedCount);
                    finished = true;
                }
                rsp.Newbies.Add(new NewbieInfo
                {
                    NewbieId = row.ID,
                    Progress = progress,
                    IsFinish = finished,
                    IsReward = rewarded
                });
                if (!newbiesByStage.TryGetValue(row.StageID, out var list))
                    newbiesByStage[row.StageID] = list = [];
                list.Add(row);
            }
        }

        if (_tables.TryGet("P_NewbieStageTable", out _))
        {
            var prevAllFinished = true;
            foreach (var stage in _tables.Rows<P_NewbieStageTable>().OrderBy(static r => r.ID))
            {
                var unlocked = stage.ID == 1 || prevAllFinished;
                rsp.Stages.Add(new NewbieStageInfo
                {
                    StageId = stage.ID,
                    IsUnlocked = unlocked,
                    IsReward = state.ClaimedNewbieStages.Contains(stage.ID)
                });
                var list = newbiesByStage.GetValueOrDefault(stage.ID);
                prevAllFinished = unlocked && list != null && list.All(r =>
                    state.ClaimedNewbieIds.Contains(r.ID) ||
                    r.NeedCount == 0 ||
                    EvaluateNewbieProgress(state, r) >= r.NeedCount);
            }
        }
        return rsp;
    }

    public SC_Newbie_Claim_Newbie_Reward_Response ClaimNewbieReward(
        GameplayContext ctx, CS_Newbie_Claim_Newbie_Reward_Request req)
    {
        if (!_tables.TryGet<P_NewbieTable>(req.NewbieId, out var row))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);

        if (ctx.State.ClaimedNewbieIds.Add(req.NewbieId))
        {
            var rewards = ParseItemPairs(row.Reward);
            foreach (var (itemId, count) in rewards)
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeNewbieEventReward);
            DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeNewbieEventReward);
        }
        return new SC_Newbie_Claim_Newbie_Reward_Response { Result = 0, NewbieId = req.NewbieId };
    }

    public SC_Newbie_Claim_Stage_Reward_Response ClaimNewbieStageReward(
        GameplayContext ctx, CS_Newbie_Claim_Stage_Reward_Request req)
    {
        if (!_tables.TryGet<P_NewbieStageTable>(req.StageId, out var row))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);

        if (ctx.State.ClaimedNewbieStages.Add(req.StageId))
        {
            var rewards = ParseItemPairs(row.Reward);
            foreach (var (itemId, count) in rewards)
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeNewbieStageReward);
            DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeNewbieStageReward);
        }
        return new SC_Newbie_Claim_Stage_Reward_Response { Result = 0, StageId = req.StageId };
    }

    public void SyncNewbieProgress(GameplayContext ctx)
    {
        if (!_tables.TryGet("P_NewbieTable", out _)) return;
        var state = ctx.State;
        var updated = new List<NewbieInfo>();
        foreach (var row in _tables.Rows<P_NewbieTable>().OrderBy(static r => r.ID))
        {
            var prev = state.NewbieProgress.GetValueOrDefault(row.ID);
            var cur = EvaluateNewbieProgress(state, row);
            if (cur == prev) continue;
            state.NewbieProgress[row.ID] = cur;
            var rewarded = state.ClaimedNewbieIds.Contains(row.ID);
            var finished = rewarded || row.NeedCount == 0 || cur >= row.NeedCount;
            updated.Add(new NewbieInfo
            {
                NewbieId = row.ID,
                Progress = rewarded ? Math.Max(cur, row.NeedCount) : cur,
                IsFinish = finished,
                IsReward = rewarded
            });
        }
        if (updated.Count > 0)
        {
            ctx.Notify(Cmd.ScNewbieProgressUpdateNtf, new SC_Newbie_Progress_Update_Ntf
            {
                Newbies = { updated }
            });
        }
    }

    private ulong EvaluateNewbieProgress(GameplayState state, P_NewbieTable row)
    {
        var saved = state.NewbieProgress.GetValueOrDefault(row.ID);
        var args = row.Args.Select(static a => a.ToStringUtf8()).ToArray();
        var (computed, _) = _evaluator.Evaluate(state, _regions, row.SubType, args, row.NeedCount);
        var max = Math.Max(saved, computed);
        return row.NeedCount > 0 ? Math.Min(max, row.NeedCount) : max;
    }

    // -------------------------------------------------------------------------
    // Repeatable Dungeons & Universal Reward (20703, 20202, 20204, 20212, 22600)
    // -------------------------------------------------------------------------

    public SC_Dungeons_Full_Data GetDungeonsFullData(GameplayContext ctx)
    {
        var common = new CSDungeonsCommonData();
        foreach (var (id, count) in ctx.State.DungeonPassCounts.OrderBy(static x => x.Key))
            common.DungeonsList.Add(new CSOneDungeonsFinishData { Id = id, Count = count });

        var groups = new DungeonsGroupState();
        if (_tables.TryGet("P_RepeatableDungeonsGroupTable", out _))
        {
            foreach (var row in _tables.Rows<P_RepeatableDungeonsGroupTable>().OrderBy(static r => r.ID))
            {
                groups.List.Add(new OneDungeonsGroupState
                {
                    DungeonsGroupId = row.ID,
                    State = row.BAutoUnlock || ctx.State.UnlockedDungeonGroups.Contains(row.ID) ? 2 : 1
                });
            }
        }

        var selectRewards = new CSDungeonsSelectReward();
        foreach (var (id, sel) in ctx.State.DungeonRewardSelections.OrderBy(static x => x.Key))
        {
            selectRewards.List.Add(new CSOneDungeonsSelectReward
            {
                DungeonsId = id,
                SelectDropId = sel.SelectDropId,
                ContinuousTimes = Math.Max(1u, sel.ContinuousTimes)
            });
        }

        return new SC_Dungeons_Full_Data
        {
            Data = new CSDungeonsData
            {
                CommonData = common,
                HordeData = new CSHordeData(),
                WaitRewardData = new CSDungeonsWaitReward(),
                GroupStateData = groups,
                SelectRewardData = selectRewards
            }
        };
    }

    public SC_Dungeons_Group_Unlock_Rsp UnlockDungeonGroup(GameplayContext ctx, CS_Dungeons_Group_Unlock_Req req)
    {
        if (ctx.State.UnlockedDungeonGroups.Add(req.DungeonsGroupId))
        {
            ctx.Notify(Cmd.ScDungeonsGroupActivateNtf, new SC_Dungeons_Group_Activate_Ntf
            {
                DungeonsGroupId = req.DungeonsGroupId
            });
        }
        return new SC_Dungeons_Group_Unlock_Rsp { Result = 0, DungeonsGroupId = req.DungeonsGroupId };
    }

    private ulong NextDungeonPlayId()
    {
        var value = unchecked((ulong)Interlocked.Increment(ref _nextDungeonPlayId));
        return value == 0 ? 1UL : value;
    }

    private uint ComputeDungeonRemainCount(GameplayState state, P_DungeonsTypeTable? dtype)
    {
        if (dtype == null || dtype.LimitType <= 1 || dtype.LimitParam == 0)
            return 0u;
        uint used = 0;
        foreach (var (did, cnt) in state.DungeonPassCounts)
        {
            if (_tables.TryGet<P_RepeatableDungeonsTable>(did, out var d) && d.DungeonTypeID == dtype.ID)
                used += cnt;
        }
        return dtype.LimitParam > used ? dtype.LimitParam - used : 0u;
    }

    public SC_Dungeons_Enter EnterDungeon(GameplayContext ctx, CS_Dungeons_Enter req)
    {
        var times = Math.Max(1u, req.ContinuousTimes);
        ctx.State.ActiveDungeonId = req.DungeonsId;
        ctx.State.ActiveDungeonRewardDropId = req.RewardSelectDropId;
        ctx.State.ActiveDungeonContinuousTimes = times;
        ctx.State.ActiveDungeonPlayId = NextDungeonPlayId();
        ctx.State.ActiveDungeonBattleId = 0;
        ctx.AfterCommit(() => ctx.Player.SettledDungeonFinish = null);
        ActivateDungeonTeam?.Invoke(ctx, req.DungeonsId);
        return new SC_Dungeons_Enter
        {
            Result = 0,
            DungeonsId = req.DungeonsId,
            ContinuousTimes = times
        };
    }

    public SC_Dungeons_Enter_Already EnterDungeonAlready(GameplayContext ctx)
    {
        var rsp = new SC_Dungeons_Enter_Already
        {
            Result = 0,
            CurSystem = ctx.State.ActiveDungeonId != 0
                ? EnmDungeonsSystemType.EstDungeons
                : (ctx.State.CurAbyssId != 0 ? EnmDungeonsSystemType.EstAbyss : EnmDungeonsSystemType.EstInvalid)
        };
        if (ctx.State.ActiveDungeonId != 0)
        {
            var playId = ctx.State.ActiveDungeonPlayId != 0
                ? ctx.State.ActiveDungeonPlayId
                : NextDungeonPlayId();
            rsp.DungeonsInfo = new DungeonsCurrentData
            {
                DungeonsId = (uint)ctx.State.ActiveDungeonId,
                BattleId = ctx.State.ActiveDungeonBattleId,
                PlayId = playId,
                ContinuousTimes = Math.Max(1u, ctx.State.ActiveDungeonContinuousTimes)
            };
        }
        return rsp;
    }

    public SC_Dungeons_Current_Data UpdateDungeonCurrentData(GameplayContext ctx, CS_Dungeons_Current_Data req)
    {
        if (req.Info != null)
        {
            if (req.Info.DungeonsId != 0)
                ctx.State.ActiveDungeonId = req.Info.DungeonsId;
            ctx.State.ActiveDungeonBattleId = req.Info.BattleId;
            if (req.Info.ContinuousTimes > 0)
                ctx.State.ActiveDungeonContinuousTimes = req.Info.ContinuousTimes;
        }
        if (ctx.State.ActiveDungeonId != 0 && ctx.State.ActiveDungeonPlayId == 0)
            ctx.State.ActiveDungeonPlayId = NextDungeonPlayId();
        return new SC_Dungeons_Current_Data
        {
            Result = 0,
            Info = new DungeonsCurrentData
            {
                DungeonsId = (uint)ctx.State.ActiveDungeonId,
                BattleId = ctx.State.ActiveDungeonBattleId,
                PlayId = ctx.State.ActiveDungeonPlayId,
                ContinuousTimes = Math.Max(1u, ctx.State.ActiveDungeonContinuousTimes)
            }
        };
    }

    public SC_Dungeons_Replay ReplayDungeon(GameplayContext ctx, CS_Dungeons_Replay req)
    {
        var playId = NextDungeonPlayId();
        if (req.DungeonsId != 0) ctx.State.ActiveDungeonId = req.DungeonsId;
        ctx.State.ActiveDungeonPlayId = playId;
        ctx.State.ActiveDungeonBattleId = 0;
        ctx.AfterCommit(() => ctx.Player.SettledDungeonFinish = null);
        return new SC_Dungeons_Replay
        {
            Result = 0,
            DungeonsId = req.DungeonsId,
            PlayId = playId
        };
    }

    public SC_Dungeons_Select_Reward_Rsp SelectDungeonReward(GameplayContext ctx, CS_Dungeons_Select_Reward_Req req)
    {
        var times = Math.Max(1u, req.ContinuousTimes);
        ctx.State.DungeonRewardSelections[req.DungeonsId] = new SavedDungeonRewardSelection
        {
            SelectDropId = req.SelectDropId,
            ContinuousTimes = times
        };
        ctx.State.ActiveDungeonRewardDropId = req.SelectDropId;
        ctx.State.ActiveDungeonContinuousTimes = times;
        return new SC_Dungeons_Select_Reward_Rsp
        {
            Result = 0,
            DungeonsId = req.DungeonsId,
            SelectDropId = req.SelectDropId,
            ContinuousTimes = times
        };
    }

    public SC_Dungeons_Sweep_Rsp SweepDungeon(GameplayContext ctx, CS_Dungeons_Sweep_Req req)
    {
        if (!_tables.TryGet<P_RepeatableDungeonsTable>(req.DungeonsId, out var dungeon))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        var count = Math.Max(1u, req.Count);
        uint vitalityCost = 0;
        if (_tables.TryGet<P_DungeonsTypeTable>(dungeon.DungeonTypeID, out var dtype))
            vitalityCost = dtype.VitalityCost;
        var totalCost = vitalityCost * count;
        if (totalCost > 0)
        {
            var curStamina = ctx.State.Stamina ?? MaxStamina();
            var nextStamina = curStamina >= totalCost ? curStamina - totalCost : 0u;
            ctx.State.Stamina = nextStamina;
            ctx.State.TotalStaminaSpent += curStamina - nextStamina;
            ctx.NotifyBefore(Cmd.ScPlayerAttrUpdateNtf, new SC_PlayerAttr_Update_Ntf
            {
                UpdateAttrs =
                {
                    new PlayerAttr { AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaCur, ValueUint32 = nextStamina },
                    new PlayerAttr { AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaFulltime, ValueInt64 = ctx.State.StaminaFullTime }
                }
            });
        }
        ctx.State.DungeonPassCounts[req.DungeonsId] =
            ctx.State.DungeonPassCounts.GetValueOrDefault(req.DungeonsId) + count;
        NotifyExternalQuestEvent?.Invoke(ctx);
        var dropIds = ctx.State.DungeonRewardSelections.TryGetValue(req.DungeonsId, out var sel) &&
                      sel.SelectDropId != 0 && dungeon.RewardDrop.Contains(sel.SelectDropId)
            ? new[] { sel.SelectDropId }
            : dungeon.RewardDrop.ToArray();
        var granted = new Dictionary<uint, uint>();
        for (var i = 0; i < count; i++)
        {
            foreach (var dropId in dropIds)
            {
                foreach (var (itemId, itemCount) in _drops.ResolveDrop(dropId))
                {
                    _drops.GrantItem(ctx, itemId, itemCount, EnmItemReason.EnmItemChangeDungeonsEnd);
                    granted[itemId] = granted.GetValueOrDefault(itemId) + itemCount;
                }
            }
        }
        var rsp = new SC_Dungeons_Sweep_Rsp { Result = 0, DungeonsId = req.DungeonsId };
        foreach (var (itemId, itemCount) in granted)
            rsp.RewardList.Add(new CmdItem { ItemId = itemId, ItemNum = itemCount });
        return rsp;
    }

    public SC_Dungeons_Finish FinishDungeon(GameplayContext ctx, CS_Dungeons_Finish req)
    {
        var dungeonId = req.DungeonsId != 0 ? req.DungeonsId : ctx.State.ActiveDungeonId;
        if (!req.Victory &&
            ctx.Player.SettledDungeonFinish is { } settled &&
            settled.DungeonId == dungeonId &&
            settled.PlayId != 0 &&
            settled.PlayId == ctx.State.ActiveDungeonPlayId)
        {
            ctx.SessionOnly = true;
            return settled.Response.Clone();
        }

        P_RepeatableDungeonsTable? dungeon = null;
        if (dungeonId != 0)
            _tables.TryGet<P_RepeatableDungeonsTable>(dungeonId, out dungeon);
        P_DungeonsTypeTable? dtype = dungeon != null && _tables.TryGet<P_DungeonsTypeTable>(dungeon.DungeonTypeID, out var dt)
            ? dt
            : null;

        if (!req.Victory)
        {
            ctx.SessionOnly = true;
            return new SC_Dungeons_Finish
            {
                Result = (int)EnmTextCode.EnmTextDungeonsFail,
                RemainCount = ComputeDungeonRemainCount(ctx.State, dtype)
            };
        }

        var worldLvBefore = ctx.State.WorldLevel;
        var prevCount = dungeonId != 0 ? ctx.State.DungeonPassCounts.GetValueOrDefault(dungeonId) : 0u;
        if (dungeonId != 0)
            ctx.State.DungeonPassCounts[dungeonId] = prevCount + 1;

        NotifyExternalQuestEvent?.Invoke(ctx);

        var rewardOrder = new List<uint>();
        var rewardTotals = new Dictionary<uint, uint>();
        if (dungeon != null && dtype is { RewardMethod: 1 })
        {
            void GrantDirectDrop(uint dropId)
            {
                foreach (var (itemId, itemCount) in _drops.ResolveDrop(dropId))
                {
                    _drops.GrantItem(ctx, itemId, itemCount, EnmItemReason.EnmItemChangeDungeonsEnd);
                    if (!rewardTotals.ContainsKey(itemId))
                    {
                        rewardOrder.Add(itemId);
                        rewardTotals[itemId] = itemCount;
                    }
                    else
                    {
                        rewardTotals[itemId] += itemCount;
                    }
                }
            }

            if (prevCount == 0 && dungeon.FirstPassRewardDrop != 0)
                GrantDirectDrop(dungeon.FirstPassRewardDrop);
            if (dungeon.RewardDrop.Count > 0 && (prevCount == 0 || dtype.Type != 9))
            {
                foreach (var dropId in dungeon.RewardDrop)
                    GrantDirectDrop(dropId);
            }
        }

        if (dungeonId != 0)
        {
            var dataNtf = new SC_Dungeons_Data_Ntf
            {
                FinishCount = { new CSOneDungeonsFinishData { Id = dungeonId, Count = prevCount + 1 } }
            };
            if (dtype != null)
            {
                uint typeTotal = 0;
                foreach (var (did, cnt) in ctx.State.DungeonPassCounts)
                    if (_tables.TryGet<P_RepeatableDungeonsTable>(did, out var dr) && dr.DungeonTypeID == dtype.ID)
                        typeTotal += cnt;
                dataNtf.Info.Add(new CSDungeonsTypeInstanceData
                {
                    TypeInstance = dtype.ID,
                    CountDay = dtype.LimitType == 2 ? typeTotal : 0u,
                    CountWeek = dtype.LimitType == 3 ? typeTotal : 0u
                });
            }
            ctx.Notify(Cmd.ScDungeonsDataNtf, dataNtf);
        }

        var rsp = new SC_Dungeons_Finish
        {
            Result = 0,
            TeamLvBefore = worldLvBefore,
            TeamLvAfter = ctx.State.WorldLevel,
            ContinuousTimes = Math.Max(1u, ctx.State.ActiveDungeonContinuousTimes),
            RemainCount = ComputeDungeonRemainCount(ctx.State, dtype)
        };
        foreach (var itemId in rewardOrder)
            rsp.RewardList.Add(new CmdItem { ItemId = itemId, ItemNum = rewardTotals[itemId] });
        if (req.HordeData != null)
            rsp.HordeData = new HordeFinishDataRes { KillCount = req.HordeData.KillCount };

        var playId = ctx.State.ActiveDungeonPlayId;
        if (dungeonId != 0 && playId != 0)
            ctx.AfterCommit(() => ctx.Player.SettledDungeonFinish = new(dungeonId, playId, rsp.Clone()));
        return rsp;
    }

    public SC_Get_Reward GetReward(GameplayContext ctx, CS_Get_Reward req)
    {
        var rsp = new SC_Get_Reward
        {
            Result = 0,
            Method = req.Method,
            Id = req.Id ?? new RewardId()
        };
        if (req.Id == null || req.Id.BusinessType != 1)
            return rsp;

        var dungeonId = req.Id.BusinessParam;
        if (!_tables.TryGet<P_RepeatableDungeonsTable>(dungeonId, out var dungeon))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);

        uint vitalityCost = 0;
        uint multiplier = Math.Max(1u, ctx.State.ActiveDungeonContinuousTimes);
        if (_tables.TryGet<P_DungeonsTypeTable>(dungeon.DungeonTypeID, out var dtype))
        {
            vitalityCost = dtype.VitalityCost;
            if (req.Method >= 2 && dtype.MultiReward >= 2)
                multiplier = Math.Max(multiplier, dtype.MultiReward);
        }

        var totalCost = vitalityCost * multiplier;
        if (totalCost > 0)
        {
            var curStamina = ctx.State.Stamina ?? MaxStamina();
            var nextStamina = curStamina >= totalCost ? curStamina - totalCost : 0u;
            ctx.State.Stamina = nextStamina;
            ctx.State.TotalStaminaSpent += curStamina - nextStamina;
            ctx.NotifyBefore(Cmd.ScPlayerAttrUpdateNtf, new SC_PlayerAttr_Update_Ntf
            {
                UpdateAttrs =
                {
                    new PlayerAttr { AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaCur, ValueUint32 = nextStamina },
                    new PlayerAttr { AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaFulltime, ValueInt64 = ctx.State.StaminaFullTime }
                }
            });
        }

        var dropIds = ctx.State.ActiveDungeonRewardDropId != 0 &&
                      dungeon.RewardDrop.Contains(ctx.State.ActiveDungeonRewardDropId)
            ? new[] { ctx.State.ActiveDungeonRewardDropId }
            : dungeon.RewardDrop.ToArray();

        var granted = new Dictionary<uint, uint>();
        for (var i = 0; i < multiplier; i++)
        {
            foreach (var dropId in dropIds)
            {
                foreach (var (itemId, count) in _drops.ResolveDrop(dropId))
                {
                    _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeDungeonsEnd);
                    granted[itemId] = granted.GetValueOrDefault(itemId) + count;
                }
            }
        }
        foreach (var (itemId, count) in granted)
            rsp.Items.Add(new CmdItem { ItemId = itemId, ItemNum = count });
        if (Diagnostics.Replay.ReplayRngContext.Current?.TryTakeExtraRewardItems(out var extraItems) == true)
        {
            foreach (var (itemId, count) in extraItems)
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeDungeonsEnd);
                rsp.ExtraItems.Add(new CmdItem { ItemId = itemId, ItemNum = count });
            }
        }
        return rsp;
    }

    // -------------------------------------------------------------------------
    // Achievements (20450, 20452)
    // -------------------------------------------------------------------------

    public void SyncAchievements(GameplayContext ctx)
    {
        if (!_tables.TryGet("P_AchievementTable", out _)) return;
        var now = NowUnix();
        foreach (var row in _tables.Rows<P_AchievementTable>())
        {
            var prev = ctx.State.AchievementProgress.GetValueOrDefault(row.ID);
            var args = row.Args.Select(static a => a.ToStringUtf8()).ToArray();
            var (computed, _) = _evaluator.Evaluate(ctx.State, _regions, row.SubType, args, row.NeedCount);
            var next = row.NeedCount > 0 ? Math.Min(Math.Max(prev, computed), row.NeedCount) : Math.Max(prev, computed);
            if (next <= prev) continue;
            ctx.State.AchievementProgress[row.ID] = next;
            if ((row.NeedCount == 0 || prev < row.NeedCount) && (row.NeedCount == 0 || next >= row.NeedCount))
            {
                ctx.Notify(Cmd.ScAchievementCompleteNotify, new SC_Achievement_Complete_Notify
                {
                    AchievementId = row.ID,
                    Progress = next,
                    FinishTime = now
                });
            }
        }
    }

    public SC_Achievement_Query QueryAchievements(GameplayContext ctx)
    {
        var data = new AchievementData();
        if (_tables.TryGet("P_AchievementTable", out _))
        {
            foreach (var row in _tables.Rows<P_AchievementTable>().OrderBy(static r => r.ID))
            {
                var saved = ctx.State.AchievementProgress.GetValueOrDefault(row.ID);
                var args = row.Args.Select(static a => a.ToStringUtf8()).ToArray();
                var (computed, _) = _evaluator.Evaluate(ctx.State, _regions, row.SubType, args, row.NeedCount);
                var progress = row.NeedCount > 0 ? Math.Min(Math.Max(saved, computed), row.NeedCount) : Math.Max(saved, computed);
                var claimed = ctx.State.ClaimedAchievements.Contains(row.ID);
                if (claimed) progress = Math.Max(progress, row.NeedCount);
                data.AchievementList.Add(new Achievement
                {
                    AchievementId = row.ID,
                    Progress = progress,
                    IsRewarded = claimed
                });
            }
        }
        return new SC_Achievement_Query { Data = data };
    }

    public SC_Achievement_Claim_Reward ClaimAchievementReward(GameplayContext ctx, CS_Achievement_Claim_Reward req)
    {
        var awards = new List<(uint ItemId, uint Count)>();
        foreach (var achId in req.AllAchievementIds)
        {
            if (_tables.TryGet<P_AchievementTable>(achId, out var ach) && ctx.State.ClaimedAchievements.Add(achId))
                awards.AddRange(ParseItemPairs(ach.Reward));
        }
        foreach (var grpId in req.AllAchievementGroupIds)
        {
            if (_tables.TryGet<P_AchievementGroupTable>(grpId, out var grp) && ctx.State.ClaimedAchievementGroups.Add(grpId))
                awards.AddRange(ParseItemPairs(grp.Reward));
        }
        foreach (var (itemId, count) in awards)
            _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeAchievement);
        DropService.PushAwardShow(ctx, awards, EnmItemReason.EnmItemChangeAchievement);
        return new SC_Achievement_Claim_Reward
        {
            Result = 0,
            AllAchievementIds = { req.AllAchievementIds },
            AllAchievementGroupIds = { req.AllAchievementGroupIds }
        };
    }

    // -------------------------------------------------------------------------
    // Daily Missions (21150, 21152, 21154)
    // -------------------------------------------------------------------------

    public SC_Daily_Mission_Query QueryDailyMissions(GameplayContext ctx)
    {
        var list = new DailyMissionListData();
        if (_tables.TryGet("P_DailyMissionTable", out _))
        {
            foreach (var row in _tables.Rows<P_DailyMissionTable>().OrderBy(static r => r.ID))
            {
                var saved = ctx.State.DailyMissionProgress.GetValueOrDefault(row.ID);
                var args = row.Args.Select(static a => a.ToStringUtf8()).ToArray();
                var (computed, _) = _evaluator.Evaluate(ctx.State, _regions, row.SubType, args, row.NeedCount);
                var progress = (uint)Math.Min(Math.Max(saved, computed), uint.MaxValue);
                if (row.ID == 1 && progress == 0) progress = 1;
                if (row.NeedCount > 0) progress = (uint)Math.Min(progress, row.NeedCount);
                var claimed = ctx.State.ClaimedDailyMissions.Contains(row.ID);
                if (claimed) progress = Math.Max(progress, (uint)Math.Min(row.NeedCount, uint.MaxValue));
                list.MissionItems.Add(new DailyMissionItem
                {
                    MissionId = row.ID,
                    Progress = progress,
                    IsClaimed = claimed
                });
            }
        }
        var rewardData = new DailyMissionRewardData();
        rewardData.ClaimedRewardids.Add(ctx.State.ClaimedDailyRewardIds.Order());
        return new SC_Daily_Mission_Query
        {
            Data = new DailyMissionData
            {
                ActivePoint = ctx.State.DailyActivePoint,
                MissionListData = list,
                RewardData = rewardData
            }
        };
    }

    public SC_Daily_Mission_ActivePoint_Claim ClaimDailyMissionActivePoint(
        GameplayContext ctx, CS_Daily_Mission_ActivePoint_Claim req)
    {
        var claimedItems = new List<DailyMissionItem>();
        var syncedIds = Diagnostics.Replay.ReplayRngContext.Current?.TryTakeDailyMissionClaims(out var syncedClaims) == true
            ? syncedClaims.ToDictionary(static c => c.MissionId)
            : null;
        if (_tables.TryGet("P_DailyMissionTable", out _))
        {
            foreach (var row in _tables.Rows<P_DailyMissionTable>())
            {
                if (ctx.State.ClaimedDailyMissions.Contains(row.ID)) continue;
                var progress = ctx.State.DailyMissionProgress.GetValueOrDefault(row.ID);
                if (row.ID == 1 && progress == 0) progress = 1;
                var isRequested = row.ID == req.MissionId || (syncedIds?.ContainsKey(row.ID) == true);
                var isReady = row.NeedCount == 0 || progress >= row.NeedCount;
                if (!isRequested && !isReady) continue;
                if (syncedIds != null && syncedIds.TryGetValue(row.ID, out var syncedItem) && syncedItem.Progress > progress)
                    progress = syncedItem.Progress;
                else if (isRequested && !isReady && row.NeedCount > 0)
                    progress = (uint)Math.Min(row.NeedCount, uint.MaxValue);
                ctx.State.ClaimedDailyMissions.Add(row.ID);
                ctx.State.DailyActivePoint += row.ActivePoint;
                claimedItems.Add(new DailyMissionItem
                {
                    MissionId = row.ID,
                    Progress = progress,
                    IsClaimed = true
                });
            }
        }
        return new SC_Daily_Mission_ActivePoint_Claim
        {
            Result = 0,
            ActivePoint = ctx.State.DailyActivePoint,
            MissionItems = { claimedItems }
        };
    }

    public SC_Daily_Mission_Reward_Claim ClaimDailyMissionReward(GameplayContext ctx)
    {
        if (_tables.TryGet("P_DailyMissionRewardTable", out _))
        {
            foreach (var row in _tables.Rows<P_DailyMissionRewardTable>().OrderBy(static r => r.ID))
            {
                if (row.NeedActivePoint > ctx.State.DailyActivePoint) continue;
                if (!ctx.State.ClaimedDailyRewardIds.Add(row.ID)) continue;
                var items = ParseItemPairs(row.Items);
                foreach (var (itemId, count) in items)
                    _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeDailyMissionReward);
                DropService.PushAwardShow(ctx, items, EnmItemReason.EnmItemChangeDailyMissionReward);
            }
        }
        return new SC_Daily_Mission_Reward_Claim
        {
            Result = 0,
            RewardData = new DailyMissionRewardData
            {
                ClaimedRewardids = { ctx.State.ClaimedDailyRewardIds.Order() }
            }
        };
    }

    // -------------------------------------------------------------------------
    // Character Affinity (22300, 22304, 22306, 22308, 22310, 22312, 22316, 22318, 22328, 22335)
    // -------------------------------------------------------------------------

    private SavedAffinityInfo EnsureAffinity(GameplayState state, ulong charUid)
    {
        if (!state.Affinities.TryGetValue(charUid, out var info))
        {
            info = new SavedAffinityInfo
            {
                Level = 1,
                RemainingDayGiftCnt = 3,
                TotalCompanionDays = 1
            };
            state.Affinities[charUid] = info;
        }
        return info;
    }

    private void EnsureAllAffinities(GameplayState state)
    {
        foreach (var ch in state.Characters.Owned.Values)
            EnsureAffinity(state, ch.InstId);
    }

    private static AffinityInfo ToProtoAffinity(ulong charUid, SavedAffinityInfo saved)
    {
        var proto = new AffinityInfo
        {
            CharUid = charUid,
            Level = saved.Level,
            Exp = saved.Exp,
            AssistantPos = saved.AssistantPos,
            RemainingDayGiftCnt = saved.RemainingDayGiftCnt,
            RemainingExtraDayGiftCnt = saved.RemainingExtraDayGiftCnt,
            ClaimedRewardLevel = saved.ClaimedRewardLevel,
            TotalCompanionDays = saved.TotalCompanionDays,
            TotalGiftCount = saved.TotalGiftCount,
            CoverPhotoId = saved.CoverPhotoId,
            UnlockedMemoirPhotos = { saved.UnlockedMemoirPhotos.Order() },
            CompletedDateTaskIds = { saved.CompletedDateTaskIds.Order() },
            RedPointInfo = new AffinityRedPointInfo
            {
                ReadStage = saved.ReadStage,
                ReadIntelIds = { saved.ReadIntelIds.Order() },
                ReadVoiceIds = { saved.ReadVoiceIds.Order() },
                CompletedCoupleActionIds = { saved.CompletedCoupleActionIds.Order() },
                ReadMemoirPhotos = { saved.ReadMemoirPhotoIds.Order() },
                ReadMemoirEvents = { saved.ReadMemoirEventIds.Order() }
            }
        };
        foreach (var (locId, cnt) in saved.InviteLocationCounts.OrderBy(static x => x.Key))
        {
            var loc = new AffinityInviteLocationInfo { LocationId = locId, InviteCnt = cnt };
            if (saved.InviteScenarioIds.TryGetValue(locId, out var scenarios))
                loc.ScenarioIds.Add(scenarios);
            proto.InviteLocationList.Add(loc);
        }
        return proto;
    }

    private void AddAffinityExp(GameplayState state, ulong charUid, SavedAffinityInfo info, uint addExp)
    {
        if (addExp == 0) return;
        info.Exp += addExp;
        if (!state.Characters.Owned.TryGetValue(charUid, out var ch) || !_tables.TryGet("P_AffinityLevel", out _))
            return;
        var levels = _tables.Rows<P_AffinityLevel>()
            .Where(r => r.CharacterID == ch.CharacterId)
            .ToDictionary(static r => r.Level);
        while (levels.TryGetValue(info.Level, out var cur) && cur.Exp > 0 &&
               info.Exp >= cur.Exp && levels.ContainsKey(info.Level + 1))
        {
            info.Exp -= cur.Exp;
            info.Level++;
        }
    }

    public SC_Res_Affinity_Info GetAffinityInfo(GameplayContext ctx)
    {
        EnsureAllAffinities(ctx.State);
        var rsp = new SC_Res_Affinity_Info
        {
            TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt,
            DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
        };
        foreach (var (uid, saved) in ctx.State.Affinities)
            rsp.AffinityList.Add(ToProtoAffinity(uid, saved));
        return rsp;
    }

    public SC_Res_Affinity_Assistant SetAffinityAssistant(GameplayContext ctx, CS_Req_Affinity_Assistant req)
    {
        if (!ctx.State.Characters.Owned.ContainsKey(req.CharUid))
            throw new RuleViolation(EnmTextCode.EnmTextCharacterNotExist);
        EnsureAllAffinities(ctx.State);
        var updated = new List<AffinityInfo>();
        if (req.AssistantPos != 0)
        {
            foreach (var (uid, other) in ctx.State.Affinities)
            {
                if (uid != req.CharUid && other.AssistantPos == req.AssistantPos)
                {
                    other.AssistantPos = 0;
                    updated.Add(ToProtoAffinity(uid, other));
                }
            }
        }
        var target = EnsureAffinity(ctx.State, req.CharUid);
        target.AssistantPos = req.AssistantPos;
        var evId = (uint)(ctx.State.MemoirEvents.Count(e => e.CharUid == req.CharUid) + 1);
        var ev = new SavedMemoirEvent
        {
            CharUid = req.CharUid,
            Id = evId,
            EventType = 15,
            CreateTs = NowUnix(),
            CompanionDays = target.TotalCompanionDays
        };
        ctx.State.MemoirEvents.Add(ev);
        var protoTarget = ToProtoAffinity(req.CharUid, target);
        updated.Add(protoTarget);
        ctx.NotifyBefore(Cmd.ScAffinityMemoirEventAddNtf, new SC_Affinity_Memoir_Event_Add_Ntf
        {
            MemoirEvent = ToProtoMemoirEvent(ev)
        });
        ctx.NotifyBefore(Cmd.ScAffinityUpdateNtf, new SC_Affinity_Update_Ntf
        {
            AffinityList = { protoTarget },
            UpdateType = EnmAffinityUpdateType.Character
        });
        return new SC_Res_Affinity_Assistant { Result = 0, AffinityList = { updated } };
    }

    public SC_Res_Affinity_Gift SendAffinityGift(GameplayContext ctx, CS_Req_Affinity_Gift req)
    {
        if (!ctx.State.Characters.Owned.TryGetValue(req.CharUid, out var ch))
            throw new RuleViolation(EnmTextCode.EnmTextCharacterNotExist);
        var info = EnsureAffinity(ctx.State, req.CharUid);
        uint totalExp = 0;
        uint totalCount = 0;
        foreach (var item in req.Items)
        {
            if (item.ItemId == 0 || item.Count == 0) continue;
            ctx.Change(item.ItemId, -(long)item.Count, (int)EnmItemReason.EnmItemChangeAffinityGift);
            totalCount += item.Count;
            if (_tables.TryGet<P_AffinityGift>(item.ItemId, out var gift))
            {
                var perItem = gift.BasicValue +
                              (gift.PreferCharacters.Contains(ch.CharacterId) ? gift.ExtraValue : 0u);
                totalExp += perItem * item.Count;
            }
        }
        info.TotalGiftCount += totalCount;
        if (info.RemainingDayGiftCnt > 0) info.RemainingDayGiftCnt--;
        if (ctx.State.TotalRemainingDayGiftCnt > 0) ctx.State.TotalRemainingDayGiftCnt--;
        AddAffinityExp(ctx.State, req.CharUid, info, totalExp);
        return new SC_Res_Affinity_Gift
        {
            Result = 0,
            AffinityInfo = ToProtoAffinity(req.CharUid, info),
            TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt
        };
    }

    public SC_Res_Affinity_Reward ClaimAffinityReward(GameplayContext ctx, CS_Req_Affinity_Reward req)
    {
        if (!ctx.State.Characters.Owned.TryGetValue(req.CharUid, out var ch))
            throw new RuleViolation(EnmTextCode.EnmTextCharacterNotExist);
        var info = EnsureAffinity(ctx.State, req.CharUid);
        var granted = new List<(uint ItemId, uint Count)>();
        if (_tables.TryGet("P_AffinityLevel", out _))
        {
            foreach (var row in _tables.Rows<P_AffinityLevel>()
                         .Where(r => r.CharacterID == ch.CharacterId &&
                                     r.Level > info.ClaimedRewardLevel &&
                                     r.Level <= info.Level)
                         .OrderBy(static r => r.Level))
            {
                granted.AddRange(ParseItemPairs(row.Reward));
            }
        }
        foreach (var (itemId, count) in granted)
            _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeAffinityLevelReward);
        info.ClaimedRewardLevel = info.Level;
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeAffinityLevelReward);
        var rsp = new SC_Res_Affinity_Reward
        {
            Result = 0,
            AffinityInfo = ToProtoAffinity(req.CharUid, info)
        };
        foreach (var (itemId, count) in granted)
            rsp.Items.Add(new ItemIdCount { ItemId = itemId, Count = count });
        return rsp;
    }

    public SC_Res_Affinity_Event TriggerAffinityEvent(GameplayContext ctx, CS_Req_Affinity_Event req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        uint addExp = 0;
        if (_tables.TryGet("P_AffinityEvent", out _))
        {
            var row = _tables.Rows<P_AffinityEvent>().FirstOrDefault(r => (uint)r.Event == req.EventType);
            if (row != null) addExp = row.AffinityValue * Math.Max(1u, req.Count);
        }
        AddAffinityExp(ctx.State, req.CharUid, info, addExp);
        ctx.NotifyBefore(Cmd.ScAffinityUpdateNtf, new SC_Affinity_Update_Ntf
        {
            AffinityList = { ToProtoAffinity(req.CharUid, info) },
            UpdateType = EnmAffinityUpdateType.Character
        });
        return new SC_Res_Affinity_Event { Result = 0 };
    }

    public SC_Res_Affinity_Couple_Action AffinityCoupleAction(GameplayContext ctx, CS_Req_Affinity_Couple_Action req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        if (info.CompletedCoupleActionIds.Add(req.CoupleActionId))
            AddAffinityExp(ctx.State, req.CharUid, info, 10);
        if (_coupleActionMemoirPhoto.TryGetValue(req.CoupleActionId, out var photoId) && photoId != 0)
            info.UnlockedMemoirPhotos.Add(photoId);
        var proto = ToProtoAffinity(req.CharUid, info);
        ctx.NotifyBefore(Cmd.ScAffinityUpdateNtf, new SC_Affinity_Update_Ntf
        {
            AffinityList = { proto },
            UpdateType = EnmAffinityUpdateType.Character
        });
        ctx.NotifyBefore(Cmd.ScAffinityInfoUpdateNtf, new SC_Affinity_Info_Update_Ntf
        {
            AffinityList = { proto },
            TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt,
            DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
        });
        return new SC_Res_Affinity_Couple_Action
        {
            Result = 0,
            CharUid = req.CharUid,
            CoupleActionId = req.CoupleActionId
        };
    }

    public SC_Res_Affinity_Invite_Start StartAffinityInvite(GameplayContext ctx, CS_Req_Affinity_Invite_Start req)
    {
        if (!ctx.State.Characters.Owned.ContainsKey(req.CharUid))
            throw new RuleViolation(EnmTextCode.EnmTextCharacterNotExist);
        var info = EnsureAffinity(ctx.State, req.CharUid);
        if (ctx.State.DailyInviteRemainingCnt > 0)
            ctx.State.DailyInviteRemainingCnt--;
        var nextCnt = info.InviteLocationCounts.GetValueOrDefault(req.LocationId) + 1;
        info.InviteLocationCounts[req.LocationId] = nextCnt;
        if (req.ScenarioId != 0)
        {
            if (!info.InviteScenarioIds.TryGetValue(req.LocationId, out var scenarios))
                info.InviteScenarioIds[req.LocationId] = scenarios = [];
            if (!scenarios.Contains(req.ScenarioId))
                scenarios.Add(req.ScenarioId);
        }
        ctx.Notify(Cmd.ScAffinityInfoUpdateNtf, new SC_Affinity_Info_Update_Ntf
        {
            AffinityList = { ToProtoAffinity(req.CharUid, info) },
            TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt,
            DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
        });
        return new SC_Res_Affinity_Invite_Start
        {
            Result = 0,
            CharUid = req.CharUid,
            LocationId = req.LocationId,
            InviteCnt = nextCnt,
            DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
        };
    }

    public SC_Res_Affinity_Accept_Date_Task AcceptAffinityDateTask(GameplayContext ctx, CS_Req_Affinity_Accept_Date_Task req)
    {
        uint dateTaskId = 0;
        if (_tables.TryGet<P_AffinityInteractionReward>(req.Id, out var row) && row.DateTaskID.Count > 0)
        {
            dateTaskId = row.DateTaskID[0];
            StartQuest?.Invoke(ctx, new Quests.QuestKey(1, dateTaskId));
            var ch = ctx.State.Characters.Owned.Values.FirstOrDefault(c => c.CharacterId == row.CharacterID);
            if (ch != null)
            {
                var info = EnsureAffinity(ctx.State, ch.InstId);
                if (row.TaskMemoirPhotoID != 0)
                    info.UnlockedMemoirPhotos.Add(row.TaskMemoirPhotoID);
            }
        }
        return new SC_Res_Affinity_Accept_Date_Task
        {
            Result = 0,
            Id = req.Id,
            DateTaskId = dateTaskId
        };
    }

    public SC_Res_Affinity_Read_Voice AffinityReadVoice(GameplayContext ctx, CS_Req_Affinity_Read_Voice req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        foreach (var id in req.VoiceIds) info.ReadVoiceIds.Add(id);
        return new SC_Res_Affinity_Read_Voice
        {
            Result = 0,
            CharUid = req.CharUid,
            ReadVoiceIds = { req.VoiceIds }
        };
    }

    public SC_Res_Affinity_Read_Memoir_Photo AffinityReadMemoirPhoto(GameplayContext ctx, CS_Req_Affinity_Read_Memoir_Photo req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        foreach (var id in req.MemoirPhotoIds) info.ReadMemoirPhotoIds.Add(id);
        return new SC_Res_Affinity_Read_Memoir_Photo
        {
            Result = 0,
            CharUid = req.CharUid,
            ReadMemoirPhotos = { req.MemoirPhotoIds }
        };
    }

    public SC_Res_Affinity_Set_Cover_Photo AffinitySetCoverPhoto(GameplayContext ctx, CS_Req_Affinity_Set_Cover_Photo req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        info.CoverPhotoId = req.MemoirPhotoId;
        return new SC_Res_Affinity_Set_Cover_Photo
        {
            Result = 0,
            CharUid = req.CharUid,
            MemoirPhotoId = req.MemoirPhotoId
        };
    }

    public SC_Res_Affinity_Read_Memoir_Event AffinityReadMemoirEvent(GameplayContext ctx, CS_Req_Affinity_Read_Memoir_Event req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        foreach (var id in req.Ids)
        {
            info.ReadMemoirEventIds.Add(id);
            var ev = ctx.State.MemoirEvents.FirstOrDefault(e => e.CharUid == req.CharUid && e.Id == id);
            if (ev != null) ev.IsRead = true;
        }
        return new SC_Res_Affinity_Read_Memoir_Event
        {
            Result = 0,
            CharUid = req.CharUid,
            ReadIds = { req.Ids }
        };
    }

    public SC_Res_Affinity_Memoir_Favorite AffinityMemoirFavorite(GameplayContext ctx, CS_Req_Affinity_Memoir_Favorite req)
    {
        var ev = ctx.State.MemoirEvents.FirstOrDefault(e => e.CharUid == req.CharUid && e.Id == req.Id);
        if (ev != null) ev.IsFavorite = req.IsFavorite;
        return new SC_Res_Affinity_Memoir_Favorite
        {
            Result = 0,
            CharUid = req.CharUid,
            Id = req.Id,
            IsFavorite = req.IsFavorite
        };
    }

    public SC_Res_Affinity_Read_Stage AffinityReadStage(GameplayContext ctx, CS_Req_Affinity_Read_Stage req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        if (req.ReadStage > info.ReadStage)
        {
            info.ReadStage = req.ReadStage;
            ctx.Notify(Cmd.ScAffinityInfoUpdateNtf, new SC_Affinity_Info_Update_Ntf
            {
                AffinityList = { ToProtoAffinity(req.CharUid, info) },
                TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt,
                DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
            });
        }
        return new SC_Res_Affinity_Read_Stage { Result = 0, CharUid = req.CharUid, ReadStage = req.ReadStage };
    }

    public SC_Res_Affinity_Read_Intel AffinityReadIntel(GameplayContext ctx, CS_Req_Affinity_Read_Intel req)
    {
        var info = EnsureAffinity(ctx.State, req.CharUid);
        foreach (var id in req.IntelIds) info.ReadIntelIds.Add(id);
        ctx.Notify(Cmd.ScAffinityInfoUpdateNtf, new SC_Affinity_Info_Update_Ntf
        {
            AffinityList = { ToProtoAffinity(req.CharUid, info) },
            TotalRemainingDayGiftCnt = ctx.State.TotalRemainingDayGiftCnt,
            DailyInviteRemainingCnt = ctx.State.DailyInviteRemainingCnt
        });
        return new SC_Res_Affinity_Read_Intel
        {
            Result = 0,
            CharUid = req.CharUid,
            ReadIntelIds = { req.IntelIds }
        };
    }

    public SC_Res_Affinity_Memoir_Event_List GetAffinityMemoirEvents(GameplayContext ctx)
    {
        var rsp = new SC_Res_Affinity_Memoir_Event_List();
        foreach (var ev in ctx.State.MemoirEvents)
            rsp.MemoirEvents.Add(ToProtoMemoirEvent(ev));
        return rsp;
    }

    private static MemoirEventInfo ToProtoMemoirEvent(SavedMemoirEvent ev) => new()
    {
        CharUid = ev.CharUid,
        Id = ev.Id,
        EventType = ev.EventType,
        Param = ev.Param,
        CreateTs = ev.CreateTs,
        CompanionDays = ev.CompanionDays,
        IsFavorite = ev.IsFavorite,
        IsRead = ev.IsRead
    };

    // -------------------------------------------------------------------------
    // Letters (23000, 23003, 23005, 23009)
    // -------------------------------------------------------------------------

    private SavedLetter EnsureLetter(GameplayState state, uint letterId)
    {
        if (!state.Letters.TryGetValue(letterId, out var letter))
        {
            letter = new SavedLetter
            {
                Id = letterId,
                State = (int)EnmLetterState.Unread,
                RecvTime = NowUnix()
            };
            state.Letters[letterId] = letter;
        }
        return letter;
    }

    private static LetterData ToProtoLetter(SavedLetter letter)
    {
        var data = new LetterData
        {
            Id = letter.Id,
            State = (EnmLetterState)letter.State,
            RecvTime = letter.RecvTime,
            ReadTime = letter.ReadTime,
            ReplyTime = letter.ReplyTime,
            OptionId = letter.OptionId,
            IsRewarded = letter.IsRewarded
        };
        foreach (var item in letter.CommitItems)
            data.CommitItems.Add(new ItemIdCount { ItemId = item.ItemId, Count = item.Count });
        return data;
    }

    public void SyncLetters(GameplayContext ctx, bool push)
    {
        if (!_tables.TryGet("P_Letters", out _)) return;
        var state = ctx.State;
        var now = NowUnix();
        var added = new List<SavedLetter>();
        bool changed;
        do
        {
            changed = false;
            foreach (var cfg in _tables.Rows<P_Letters>().OrderBy(static r => r.ID))
            {
                if (state.Letters.ContainsKey(cfg.ID)) continue;
                var satisfied = cfg.Event switch
                {
                    3 => cfg.TriggerIntArgs.Count >= 2
                        ? state.Quests.Finished.Contains(new((uint)cfg.TriggerIntArgs[0], (uint)cfg.TriggerIntArgs[1]))
                        : cfg.TriggerIntArgs.Count == 1 && state.Quests.Finished.Any(k => k.Id == (uint)cfg.TriggerIntArgs[0]),
                    4 => cfg.TriggerIntArgs.Count >= 1 && _evaluator.IsStepCompleted(state, (ulong)cfg.TriggerIntArgs[0]),
                    5 => cfg.TriggerIntArgs.Count >= 2 &&
                         state.Characters.Owned.Values.Any(c =>
                             c.CharacterId == (uint)cfg.TriggerIntArgs[0] &&
                             state.Affinities.TryGetValue(c.InstId, out var a) &&
                             a.Level >= (uint)cfg.TriggerIntArgs[1]),
                    6 => cfg.TriggerIntArgs.Count >= 1 && state.TeamLevel >= (uint)cfg.TriggerIntArgs[0],
                    8 => cfg.TriggerIntArgs.Count >= 2 &&
                         state.Letters.TryGetValue((uint)cfg.TriggerIntArgs[0], out var prev) &&
                         prev.State >= (int)EnmLetterState.Replied &&
                         prev.OptionId == (uint)cfg.TriggerIntArgs[1],
                    _ => false
                };
                if (!satisfied) continue;
                var letter = new SavedLetter
                {
                    Id = cfg.ID,
                    State = (int)EnmLetterState.Unread,
                    RecvTime = now
                };
                state.Letters[cfg.ID] = letter;
                added.Add(letter);
                changed = true;
            }
        } while (changed);

        state.LettersSeeded = true;
        if (push && added.Count > 0)
        {
            foreach (var letter in added)
                ctx.Notify(Cmd.ScLetterRecvNtf, new SC_Letter_Recv_Ntf { LetterData = ToProtoLetter(letter) });
        }
    }

    public SC_Letter_All_Rsp GetLetters(GameplayContext ctx)
    {
        if (!ctx.State.LettersSeeded)
            SyncLetters(ctx, push: false);
        var rsp = new SC_Letter_All_Rsp { HasOpenedPage = ctx.State.LetterPageOpened };
        foreach (var letter in ctx.State.Letters.Values.OrderBy(static l => l.Id))
            rsp.LetterDatas.Add(ToProtoLetter(letter));
        return rsp;
    }

    public SC_Letter_Mark_Page_Opened_Rsp MarkLetterPageOpened(GameplayContext ctx)
    {
        ctx.State.LetterPageOpened = true;
        return new SC_Letter_Mark_Page_Opened_Rsp { Result = 0 };
    }

    public SC_Letter_Read_Rsp ReadLetter(GameplayContext ctx, CS_Letter_Read_Req req)
    {
        var letter = EnsureLetter(ctx.State, req.LetterId);
        if (letter.State < (int)EnmLetterState.Read)
            letter.State = (int)EnmLetterState.Read;
        if (letter.ReadTime == 0) letter.ReadTime = NowUnix();
        if (!letter.IsRewarded && _tables.TryGet<P_Letters>(req.LetterId, out var cfg) &&
            cfg.ReplyTemp == 0 && cfg.Reward.Count > 0)
        {
            var rewards = ParseItemPairs(cfg.Reward);
            foreach (var (itemId, count) in rewards)
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeLetterReward);
            DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeLetterReward);
            letter.IsRewarded = true;
        }
        return new SC_Letter_Read_Rsp { Result = 0, LetterId = req.LetterId };
    }

    public SC_Letter_Get_Reward_Rsp ClaimLetterReward(GameplayContext ctx, CS_Letter_Get_Reward_Req req)
    {
        var letter = EnsureLetter(ctx.State, req.LetterId);
        if (!letter.IsRewarded && _tables.TryGet<P_Letters>(req.LetterId, out var cfg) && cfg.Reward.Count > 0)
        {
            var rewards = ParseItemPairs(cfg.Reward);
            foreach (var (itemId, count) in rewards)
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeLetterReward);
            DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeLetterReward);
            letter.IsRewarded = true;
        }
        return new SC_Letter_Get_Reward_Rsp { Result = 0, LetterId = req.LetterId };
    }

    public SC_Letter_Reply_Rsp ReplyLetter(GameplayContext ctx, CS_Letter_Reply_Req req)
    {
        var letter = EnsureLetter(ctx.State, req.LetterId);
        letter.CommitItems.Clear();
        foreach (var item in req.CommitItems)
        {
            if (item.ItemId == 0 || item.Count == 0) continue;
            ctx.Change(item.ItemId, -(long)item.Count, (int)EnmItemReason.EnmItemChangeLetterOptionItem);
            letter.CommitItems.Add(new SavedMailItem(item.ItemId, item.Count));
        }
        var now = NowUnix();
        if (letter.ReadTime == 0) letter.ReadTime = now;
        letter.ReplyTime = now;
        letter.OptionId = req.OptionId;
        letter.State = (int)EnmLetterState.Replied;
        if (_tables.TryGet<P_Letters>(req.LetterId, out var cfg))
        {
            if (cfg.ReplyTemp != 0 && _tables.TryGet("P_Letter_ReplyContent", out _))
            {
                var opt = _tables.Rows<P_Letter_ReplyContent>()
                    .FirstOrDefault(r => r.TempId == cfg.ReplyTemp && r.OptionId == req.OptionId);
                if (opt != null)
                {
                    if (opt.Event == 1 && opt.TriggerIntArgs.Count >= 1)
                    {
                        var targetCharId = opt.TriggerIntArgs[0];
                        var ch = ctx.State.Characters.Owned.Values.FirstOrDefault(c => c.CharacterId == targetCharId);
                        if (ch != null)
                        {
                            var aff = EnsureAffinity(ctx.State, ch.InstId);
                            AddAffinityExp(ctx.State, ch.InstId, aff, 100);
                        }
                    }
                    else if (opt.Event == 2 && opt.TriggerIntArgs.Count >= 2)
                    {
                        StartQuest?.Invoke(ctx, new Quests.QuestKey(opt.TriggerIntArgs[0], opt.TriggerIntArgs[1]));
                    }
                }
            }
            if (!letter.IsRewarded && cfg.Reward.Count > 0)
            {
                var rewards = ParseItemPairs(cfg.Reward);
                foreach (var (itemId, count) in rewards)
                    _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeLetterReward);
                DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeLetterReward);
                letter.IsRewarded = true;
            }
        }
        SyncLetters(ctx, push: true);
        return new SC_Letter_Reply_Rsp
        {
            Result = 0,
            LetterId = req.LetterId,
            LetterData = ToProtoLetter(letter)
        };
    }

    // -------------------------------------------------------------------------
    // Intel Center (23407, 23412)
    // -------------------------------------------------------------------------

    public SC_Intel_Center_Info_Rsp GetIntelCenterInfo(GameplayContext ctx) => new()
    {
        Result = 0,
        IntelLevel = Math.Max(1u, ctx.State.IntelLevel),
        TotalIntelCoinEarned = ctx.State.TotalIntelCoinEarned
    };

    public SC_Intel_Upgrade_Rsp UpgradeIntelCenter(GameplayContext ctx)
    {
        var curLevel = Math.Max(1u, ctx.State.IntelLevel);
        var nextLevel = curLevel + 1;
        P_IntelLevel? row = null;
        if (_tables.TryGet("P_IntelLevel", out _))
            row = _tables.Rows<P_IntelLevel>().FirstOrDefault(r => r.IntelLevel == nextLevel);
        if (row == null)
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);

        var coinAvailable = Math.Max(ctx.State.TotalIntelCoinEarned, (ulong)Math.Max(0, ctx.Count(IntelCoinItemId)));
        if (row.UpgradeCost > 0 && coinAvailable < row.UpgradeCost)
            throw new RuleViolation("insufficient_items");

        ctx.State.IntelLevel = nextLevel;
        var rewards = ParseItemPairs(row.Reward);
        foreach (var (itemId, count) in rewards)
            _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeHouseIncome);
        DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeHouseIncome);

        var rsp = new SC_Intel_Upgrade_Rsp
        {
            Result = 0,
            NewLevel = nextLevel,
            TotalIntelCoinEarned = ctx.State.TotalIntelCoinEarned
        };
        foreach (var (itemId, count) in rewards)
            rsp.Rewards.Add(new ItemIdCount { ItemId = itemId, Count = count });
        return rsp;
    }

    // -------------------------------------------------------------------------
    // World Skill Tree (23970, 23972)
    // -------------------------------------------------------------------------

    public SC_WorldSkillTree_Data_Rsp GetWorldSkillTreeData(GameplayContext ctx)
    {
        var rsp = new SC_WorldSkillTree_Data_Rsp();
        foreach (var treeType in ctx.State.WorldSkillTrees.Keys.Order())
            rsp.Trees.Add(BuildWorldSkillTreeInfo(ctx.State, treeType));
        return rsp;
    }

    public SC_WorldSkillTree_Upgrade_Node_Rsp UpgradeWorldSkillTreeNode(
        GameplayContext ctx, CS_WorldSkillTree_Upgrade_Node_Req req)
    {
        if (!_tables.TryGet<P_WorldSkillTreeNodeTable>(req.NodeId, out var node))
            throw new RuleViolation(EnmTextCode.EnmTextWorldSkillTreeNodeNotFound);
        var treeType = req.TreeType != 0 ? req.TreeType : (uint)node.TreeType;
        if (!ctx.State.WorldSkillTrees.TryGetValue(treeType, out var nodes))
            ctx.State.WorldSkillTrees[treeType] = nodes = [];
        var nextLevel = nodes.GetValueOrDefault(req.NodeId) + 1;

        P_WorldSkillTreeNodeLevelTable? levelRow = null;
        if (_tables.TryGet("P_WorldSkillTreeNodeLevelTable", out _))
            levelRow = _tables.Rows<P_WorldSkillTreeNodeLevelTable>()
                .FirstOrDefault(r => r.NodeID == req.NodeId && r.Level == nextLevel);
        if (levelRow == null)
            throw new RuleViolation(nextLevel > 1
                ? EnmTextCode.EnmTextWorldSkillTreeAlreadyMaxLevel
                : EnmTextCode.EnmTextParamNotValid);

        var costs = new List<(uint ItemId, uint Count)>();
        foreach (var (itemId, count) in ParseItemPairs(levelRow.CostItems))
            costs.Add((itemId, count));
        foreach (var (rawId, count) in ParseItemPairs(levelRow.CostCoin))
            costs.Add((_moneyTypeToItemId.TryGetValue(rawId, out var mappedItem) ? mappedItem : rawId, count));

        foreach (var (itemId, count) in costs)
        {
            if (ctx.Count(itemId) < count)
                throw new RuleViolation(EnmTextCode.EnmTextWorldSkillTreeNoItems);
        }
        foreach (var (itemId, count) in costs)
            ctx.Change(itemId, -(long)count, (int)EnmItemReason.EnmItemChangeWorldSkillTreeUpgrade);

        nodes[req.NodeId] = nextLevel;
        return new SC_WorldSkillTree_Upgrade_Node_Rsp
        {
            Result = 0,
            TreeInfo = BuildWorldSkillTreeInfo(ctx.State, treeType)
        };
    }

    private static WorldSkillTreeInfo BuildWorldSkillTreeInfo(GameplayState state, uint treeType)
    {
        var info = new WorldSkillTreeInfo { TreeType = treeType };
        if (state.WorldSkillTrees.TryGetValue(treeType, out var nodes))
            foreach (var (nodeId, level) in nodes.OrderBy(static x => x.Key))
                info.Nodes.Add(new WorldSkillTreeNodeInfo { NodeId = nodeId, Level = level });
        return info;
    }

    // -------------------------------------------------------------------------
    // Store Goods List (24050)
    // -------------------------------------------------------------------------

    public SC_Store_Goods_List_Rsp GetStoreGoodsList(GameplayContext ctx, CS_Store_Goods_List_Req req)
    {
        var rsp = new SC_Store_Goods_List_Rsp { Result = 0, ChargeType = req.ChargeType };
        void AppendRows(string tableName)
        {
            if (!_tables.TryGet(tableName, out _)) return;
            foreach (var row in _tables.Rows(tableName))
            {
                var isHide = row.TryGet<bool>("Is_Hide", out var h) && h;
                var chargeType = row.TryGet<int>("Charge_Type", out var ct) ? (uint)ct : 0u;
                if (isHide || chargeType != req.ChargeType) continue;
                var id = row.TryGet<uint>("ID", out var rid) ? rid : 0u;
                var itemId = row.TryGet<uint>("Item_Id", out var iid) ? iid : 0u;
                var itemNum = row.TryGet<uint>("Item_num", out var inum) ? inum : 0u;
                var curType = row.TryGet<int>("Currency_Type", out var cty) ? (uint)cty : 0u;
                var curParam = row.TryGet<uint>("Currency_Param", out var cp) ? cp : 0u;
                var origPrice = row.TryGet<uint>("Original_Price", out var op) ? op : 0u;
                var fakePrice = row.TryGet<uint>("Fake_Original_Price", out var fp) ? fp : 0u;
                var onShelfStr = row.Has("On_Shelf_Time") ? row.GetText("On_Shelf_Time") : "";
                var takeDownStr = row.Has("Take_Down_Time") ? row.GetText("Take_Down_Time") : "";
                var onShelf = ScheduleTime.TryParseBeijing(onShelfStr, out var ost) ? (ulong)ost : 0UL;
                var takeDown = ScheduleTime.TryParseBeijing(takeDownStr, out var tdt) ? (ulong)tdt : 0UL;
                var maxOnce = row.TryGet<uint>("max_count_once", out var mo) ? mo : 0u;
                var limitType = row.TryGet<int>("Limit_Type", out var lt) ? (uint)lt : 0u;
                var limitParam = row.TryGet<uint>("Limit_Param", out var lp) ? lp : 0u;
                var limitCount = row.TryGet<uint>("Limit_Count", out var lc) ? lc : 0u;
                var bought = ctx.State.StoreBoughtCounts.GetValueOrDefault(id);
                rsp.Goods.Add(new StoreGoodsInfo
                {
                    Id = id,
                    ItemId = itemId,
                    ItemNum = itemNum,
                    CurrencyType = curType,
                    CurrencyParam = curParam,
                    OriginalPrice = ByteString.CopyFromUtf8(origPrice.ToString(CultureInfo.InvariantCulture)),
                    OnShelfTime = onShelf,
                    TakeDownTime = takeDown,
                    LimitCountOnce = maxOnce,
                    LimitType = limitType,
                    LimitParam = limitParam,
                    LimitCount = limitCount,
                    FakeOriginPrice = fakePrice > 0
                        ? ByteString.CopyFromUtf8(fakePrice.ToString(CultureInfo.InvariantCulture))
                        : ByteString.Empty,
                    RemainingCount = limitCount > 0 ? (uint)Math.Max(0, (int)limitCount - (int)bought) : 0u,
                    RequirementMet = true
                });
            }
        }
        AppendRows("P_StoreTable_Gift");
        AppendRows("P_StoreTable_Item");
        return rsp;
    }

    // -------------------------------------------------------------------------
    // Big Month Card (24161, 24150, 24155, 24157)
    // -------------------------------------------------------------------------

    private P_BigMonthCardPeriodTable? ResolveActiveBigMonthCardPeriod()
    {
        if (!_tables.TryGet("P_BigMonthCardPeriodTable", out _)) return null;
        var now = _clock.GetUtcNow().ToUnixTimeSeconds();
        P_BigMonthCardPeriodTable? fallback = null;
        foreach (var row in _tables.Rows<P_BigMonthCardPeriodTable>().OrderBy(static r => r.ID))
        {
            if (row.ID == 2) fallback = row;
            if (ScheduleTime.TryParseBeijing(row.StartTime.ToStringUtf8(), out var start) &&
                ScheduleTime.TryParseBeijing(row.EndTime.ToStringUtf8(), out var end) &&
                now >= start && now < end)
                return row;
        }
        return fallback ?? _tables.Rows<P_BigMonthCardPeriodTable>().OrderBy(static r => r.ID).FirstOrDefault();
    }

    private string BigMonthCardLevelTableName(uint periodId) =>
        _tables.TryGet($"P_BigMonthCardLevelTable_{periodId}", out _) ? $"P_BigMonthCardLevelTable_{periodId}" : "P_BigMonthCardLevelTable_1";

    private string BigMonthCardEventTableName(uint periodId) =>
        _tables.TryGet($"P_BigMonthCardEventTable_{periodId}", out _) ? $"P_BigMonthCardEventTable_{periodId}" : "P_BigMonthCardEventTable_1";

    public SC_Big_Month_Card_Period_Rsp GetBigMonthCardPeriod()
    {
        var period = ResolveActiveBigMonthCardPeriod();
        if (period == null) return new SC_Big_Month_Card_Period_Rsp { Period = new BigMonthCardPeriodInfo() };
        ScheduleTime.TryParseBeijing(period.StartTime.ToStringUtf8(), out var start);
        ScheduleTime.TryParseBeijing(period.EndTime.ToStringUtf8(), out var end);
        ScheduleTime.TryParseBeijing(period.BuyEndTime.ToStringUtf8(), out var buyEnd);
        return new SC_Big_Month_Card_Period_Rsp
        {
            Period = new BigMonthCardPeriodInfo
            {
                PeriodId = period.ID,
                StartTime = (uint)Math.Max(0, start),
                EndTime = (uint)Math.Max(0, end),
                BuyEndTime = (uint)Math.Max(0, buyEnd)
            }
        };
    }

    private BigMonthCardData BuildBigMonthCardData(GameplayState state, uint periodId)
    {
        var bmc = state.BigMonthCard;
        var data = new BigMonthCardData
        {
            Grade = (EnmBigMonthCardGrade)bmc.Grade,
            Level = bmc.Level,
            Exp = bmc.Exp,
            TotalDailyExp = bmc.TotalDailyExp,
            TotalWeeklyExp = bmc.TotalWeeklyExp
        };

        var levelTable = BigMonthCardLevelTableName(periodId);
        if (_tables.TryGet(levelTable, out _))
        {
            foreach (var row in _tables.Rows(levelTable).OrderBy(static r => r.TryGet<uint>("ID", out var id) ? id : 0u))
            {
                var rowId = row.TryGet<uint>("ID", out var id) ? id : 0u;
                var level = rowId % 10000;
                if (level == 0) continue;
                data.Rewards.Add(new BigMonthCardReward
                {
                    Level = level,
                    Slots =
                    {
                        new BigMonthCardRewardSlot
                        {
                            RewardGrade = EnmBigMonthCardGrade.None,
                            Unlocked = level <= bmc.Level,
                            Claimed = bmc.ClaimedFreeLevels.Contains(level)
                        },
                        new BigMonthCardRewardSlot
                        {
                            RewardGrade = EnmBigMonthCardGrade.Paid,
                            Unlocked = level <= bmc.Level && bmc.Grade >= (int)EnmBigMonthCardGrade.Paid,
                            Claimed = bmc.ClaimedPaidLevels.Contains(level)
                        }
                    }
                });
            }
        }

        var eventTable = BigMonthCardEventTableName(periodId);
        if (_tables.TryGet(eventTable, out _))
        {
            foreach (var row in _tables.Rows(eventTable)
                         .OrderBy(static r => r.TryGet<uint>("SortWeight", out var sw) ? sw : 0u)
                         .ThenBy(static r => r.TryGet<uint>("ID", out var id) ? id : 0u))
            {
                var id = row.TryGet<uint>("ID", out var rid) ? rid : 0u;
                var needCount = row.TryGet<uint>("NeedCount", out var nc) ? nc : 0u;
                var cfg = new BigMonthCardEventCfg
                {
                    Id = id,
                    EventPeriod = row.TryGet<int>("EventPeriod", out var ep) ? (uint)ep : 0u,
                    SubType = row.TryGet<int>("SubType", out var st) ? (uint)st : 0u,
                    NeedCount = needCount,
                    AddExp = row.TryGet<uint>("AddExp", out var ae) ? ae : 0u,
                    IsChargeShow = row.TryGet<bool>("IsChargeShow", out var cs) && cs,
                    PreCondition = row.TryGet<uint>("PreCondition", out var pc) ? pc : 0u,
                    JumpId = row.TryGet<uint>("JumpID", out var jid) ? jid : 0u,
                    SortWeight = row.TryGet<uint>("SortWeight", out var sw) ? sw : 0u
                };
                var args = new List<string>();
                if (row.Has("Args"))
                    foreach (var arg in row.GetTextList("Args"))
                    {
                        cfg.Args.Add(ByteString.CopyFromUtf8(arg));
                        args.Add(arg);
                    }
                var claimed = bmc.ClaimedEventIds.Contains(id);
                var (evalProg, _) = _evaluator.Evaluate(state, _regions, (int)cfg.SubType, args, needCount);
                var prog = claimed ? needCount : (uint)Math.Min(evalProg, needCount > 0 ? needCount : uint.MaxValue);
                data.Events.Add(new BigMonthCardEvent
                {
                    Cfg = cfg,
                    Progress = prog,
                    Claimed = claimed
                });
            }
        }
        return data;
    }

    public SC_Big_Month_Card_Data_Rsp GetBigMonthCardData(GameplayContext ctx)
    {
        var periodId = ResolveActiveBigMonthCardPeriod()?.ID ?? 2u;
        return new SC_Big_Month_Card_Data_Rsp { Result = 0, Data = BuildBigMonthCardData(ctx.State, periodId) };
    }

    public SC_Big_Month_Card_Claim_Event_Exp_Rsp ClaimBigMonthCardEventExp(
        GameplayContext ctx, CS_Big_Month_Card_Claim_Event_Exp_Req req)
    {
        var periodId = ResolveActiveBigMonthCardPeriod()?.ID ?? 2u;
        var bmc = ctx.State.BigMonthCard;
        var claimedIds = new List<uint>();
        uint totalAdded = 0;

        var eventTable = BigMonthCardEventTableName(periodId);
        if (_tables.TryGet(eventTable, out _))
        {
            foreach (var row in _tables.Rows(eventTable))
            {
                var id = row.TryGet<uint>("ID", out var rid) ? rid : 0u;
                if (bmc.ClaimedEventIds.Contains(id)) continue;
                var isChargeShow = row.TryGet<bool>("IsChargeShow", out var cs) && cs;
                var eventPeriod = row.TryGet<int>("EventPeriod", out var ep) ? ep : 0;
                var addExp = row.TryGet<uint>("AddExp", out var ae) ? ae : 0u;
                var match = req.ClaimAuto ? !isChargeShow : id == req.EventId;
                if (!match) continue;
                if (req.ClaimAuto && eventPeriod != 1 && id % 10 != 1) continue;
                bmc.ClaimedEventIds.Add(id);
                claimedIds.Add(id);
                totalAdded += addExp;
            }
        }

        if (totalAdded > 0)
        {
            bmc.Exp += totalAdded;
            bmc.TotalDailyExp += totalAdded;
            bmc.TotalWeeklyExp += totalAdded;
            var levelTable = BigMonthCardLevelTableName(periodId);
            if (_tables.TryGet(levelTable, out _))
            {
                var levels = new Dictionary<uint, uint>();
                foreach (var row in _tables.Rows(levelTable))
                {
                    if (!row.TryGet<uint>("ID", out var rid)) continue;
                    var lv = rid % 10000;
                    if (lv == 0) continue;
                    levels[lv] = row.TryGet<uint>("NeedExp", out var ne) ? ne : 0u;
                }
                while (levels.TryGetValue(bmc.Level + 1, out var needExp) &&
                       needExp > 0 && bmc.Exp >= needExp)
                {
                    bmc.Exp -= needExp;
                    bmc.Level++;
                }
            }
        }

        ctx.NotifyBefore(Cmd.ScBigMonthCardDataNtf, new SC_Big_Month_Card_Data_Ntf
        {
            Data = BuildBigMonthCardData(ctx.State, periodId)
        });
        return new SC_Big_Month_Card_Claim_Event_Exp_Rsp
        {
            Result = 0,
            EventId = { claimedIds },
            ClaimAuto = req.ClaimAuto,
            TotalExp = totalAdded,
            NewLevel = bmc.Level,
            NewExp = bmc.Exp
        };
    }

    public SC_Big_Month_Card_Claim_Award_Rsp ClaimBigMonthCardAward(
        GameplayContext ctx, CS_Big_Month_Card_Claim_Award_Req req)
    {
        var periodId = ResolveActiveBigMonthCardPeriod()?.ID ?? 2u;
        var bmc = ctx.State.BigMonthCard;
        var claimedLevels = new List<uint>();
        var awardedTotals = new Dictionary<uint, uint>();

        var levelTable = BigMonthCardLevelTableName(periodId);
        if (_tables.TryGet(levelTable, out _))
        {
            var rows = new Dictionary<uint, TableRow>();
            foreach (var r in _tables.Rows(levelTable))
            {
                if (!r.TryGet<uint>("ID", out var rid)) continue;
                var lv = rid % 10000;
                if (lv > 0) rows[lv] = r;
            }
            var candidates = req.ClaimAuto
                ? Enumerable.Range(1, (int)bmc.Level).Select(static i => (uint)i)
                : (req.Level > 0 && req.Level <= bmc.Level ? [req.Level] : Array.Empty<uint>());

            foreach (var lv in candidates)
            {
                if (!rows.TryGetValue(lv, out var row)) continue;
                var anyClaimed = false;
                if (bmc.ClaimedFreeLevels.Add(lv))
                {
                    anyClaimed = true;
                    var freeIds = row.GetList<uint>("FreeAwardList");
                    var freeCounts = row.GetList<uint>("FreeAwardCount");
                    if (freeIds != null && freeCounts != null)
                    {
                        var count = Math.Min(freeIds.Count, freeCounts.Count);
                        for (var i = 0; i < count; i++)
                        {
                            var itemId = freeIds[i];
                            var itemNum = freeCounts[i];
                            _drops.GrantItem(ctx, itemId, itemNum, EnmItemReason.EnmItemChangeBigMonthCardAward);
                            awardedTotals[itemId] = awardedTotals.GetValueOrDefault(itemId) + itemNum;
                        }
                    }
                }
                if (bmc.Grade >= (int)EnmBigMonthCardGrade.Paid && bmc.ClaimedPaidLevels.Add(lv))
                {
                    anyClaimed = true;
                    var paidIds = row.GetList<uint>("ChargeAwardList");
                    var paidCounts = row.GetList<uint>("ChargeAwardCount");
                    if (paidIds != null && paidCounts != null)
                    {
                        var count = Math.Min(paidIds.Count, paidCounts.Count);
                        for (var i = 0; i < count; i++)
                        {
                            var itemId = paidIds[i];
                            var itemNum = paidCounts[i];
                            _drops.GrantItem(ctx, itemId, itemNum, EnmItemReason.EnmItemChangeBigMonthCardAward);
                            awardedTotals[itemId] = awardedTotals.GetValueOrDefault(itemId) + itemNum;
                        }
                    }
                }
                if (anyClaimed) claimedLevels.Add(lv);
            }
        }

        var rsp = new SC_Big_Month_Card_Claim_Award_Rsp
        {
            Result = 0,
            Level = { claimedLevels },
            ClaimAuto = req.ClaimAuto,
            TrickTrigger = claimedLevels.Count > 0
        };
        foreach (var (itemId, count) in awardedTotals)
            rsp.Awarded.Add(new ItemIdCount { ItemId = itemId, Count = count });
        return rsp;
    }

    // -------------------------------------------------------------------------
    // Blindbox Activity (24480, 24482)
    // -------------------------------------------------------------------------

    private BlindboxActivityInfo BuildBlindboxInfo(GameplayState state, uint activityId)
    {
        var info = new BlindboxActivityInfo { ActivityId = activityId };
        if (state.BlindboxDraws.TryGetValue(activityId, out var records))
            foreach (var rec in records)
                info.DrawRecords.Add(new BlindboxDrawRecord { DropId = rec.DropId, DrawTime = rec.DrawTime });
        return info;
    }

    private EnmTextCode? ValidateBlindboxAccess(GameplayState state, uint activityId)
    {
        if (_activityUiFeatureId != 0 && !state.UnlockedFeatures.Contains(_activityUiFeatureId))
            return EnmTextCode.EnmTextNotUnlock;

        if (!_tables.TryGet<P_NewActivityTable>(activityId, out var row) ||
            row.Invalid != 0 ||
            row.Type != 9 ||
            !_activitySchedule.IsActive(activityId) ||
            (row.FeatureLock != 0 && !state.UnlockedFeatures.Contains(row.FeatureLock)))
            return EnmTextCode.EnmTextActivityIdInvalid;

        return null;
    }

    public SC_BlindboxActivity_Data_Rsp GetBlindboxData(GameplayContext ctx, CS_BlindboxActivity_Data_Req req)
    {
        var err = ValidateBlindboxAccess(ctx.State, req.ActivityId);
        if (err is { } code)
        {
            ctx.SessionOnly = true;
            return new SC_BlindboxActivity_Data_Rsp
            {
                Result = (int)code,
                Info = new BlindboxActivityInfo { ActivityId = req.ActivityId }
            };
        }
        return new SC_BlindboxActivity_Data_Rsp
        {
            Result = 0,
            Info = BuildBlindboxInfo(ctx.State, req.ActivityId)
        };
    }

    public SC_Blindbox_Draw_Rsp DrawBlindbox(GameplayContext ctx, CS_Blindbox_Draw_Req req)
    {
        if (ValidateBlindboxAccess(ctx.State, req.ActivityId) is { } code)
            throw new RuleViolation(code);

        var box = _tables.TryGet("P_BlindBoxTable", out _)
            ? _tables.Rows<P_BlindBoxTable>().FirstOrDefault(r => r.ActivityID == req.ActivityId)
            : null;
        if (box == null)
            throw new RuleViolation(EnmTextCode.EnmTextBlindboxConfigInvalid);

        if (!ctx.State.BlindboxDraws.TryGetValue(req.ActivityId, out var records))
            ctx.State.BlindboxDraws[req.ActivityId] = records = [];

        var pullIndex = records.Count;
        if (pullIndex >= box.PullCount)
            throw new RuleViolation(EnmTextCode.EnmTextBlindboxPoolEmpty);

        var costAmount = pullIndex < box.CoinCosts.Count ? box.CoinCosts[pullIndex] : 0u;
        var rsp = new SC_Blindbox_Draw_Rsp { Result = 0 };
        if (costAmount > 0)
        {
            ctx.Change(_blindboxMoneyId, -(long)costAmount, (int)EnmItemReason.EnmItemChangeBlindboxDrawCost);
            rsp.Cost.Add(new ItemIdCount { ItemId = _blindboxMoneyId, Count = costAmount });
        }

        var drawnIds = records.Select(static r => r.DropId).ToHashSet();
        var candidates = _tables.TryGet("P_BlindBoxDropTable", out _)
            ? _tables.Rows<P_BlindBoxDropTable>()
                .Where(r => r.BlindBoxID == box.BlindBoxID && !drawnIds.Contains(r.ID))
                .ToList()
            : [];
        if (candidates.Count == 0)
            throw new RuleViolation(EnmTextCode.EnmTextBlindboxPoolEmpty);

        var weights = candidates.Select(r =>
            pullIndex < r.PullWeights.Count ? r.PullWeights[pullIndex] : 1u).ToArray();
        var totalWeight = weights.Sum(static w => (long)w);
        var chosen = candidates[0];
        if (Diagnostics.Replay.ReplayRngContext.Current?.TryTakeBlindboxDropId(out var syncedDropId) == true &&
            candidates.FirstOrDefault(c => c.ID == syncedDropId) is { } syncedChoice)
        {
            chosen = syncedChoice;
        }
        else if (totalWeight > 0)
        {
            var roll = Random.Shared.NextInt64(totalWeight);
            for (var i = 0; i < candidates.Count; i++)
            {
                roll -= weights[i];
                if (roll < 0) { chosen = candidates[i]; break; }
            }
        }

        var rec = new SavedBlindboxRecord { DropId = chosen.ID, DrawTime = NowUnix() };
        records.Add(rec);
        _drops.GrantItem(ctx, chosen.ItemID, chosen.ItemCount, EnmItemReason.EnmItemChangeBlindboxDrawReward);
        DropService.PushAwardShow(ctx, [(chosen.ItemID, chosen.ItemCount)], EnmItemReason.EnmItemChangeBlindboxDrawReward);

        rsp.DrawRecord = new BlindboxDrawRecord { DropId = rec.DropId, DrawTime = rec.DrawTime };
        rsp.Info = BuildBlindboxInfo(ctx.State, req.ActivityId);
        return rsp;
    }
}
