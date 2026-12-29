using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed class ActivityService
{
    private const long UtcPlus8OffsetSeconds = 28800;
    private const long SecondsPerDay = 86400;

    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly TimeProvider _clock;
    private readonly ActivityScheduleService _schedule;
    private readonly Dictionary<ulong, (uint QuestId, int StepIndex)> _mainStepToQuest = [];

    public ActivityService(ITableManager tables, DropService drops, TimeProvider clock,
        ActivityScheduleService? schedule = null)
    {
        _tables = tables;
        _drops = drops;
        _clock = clock;
        _schedule = schedule ?? new ActivityScheduleService(tables, clock);

        if (tables.TryGet("P_TasksList_QuestMain", out _))
        {
            foreach (var quest in tables.Rows<P_TasksList_QuestMain>())
            {
                for (var i = 0; i < quest.Steps.Count; i++)
                    _mainStepToQuest.TryAdd(quest.Steps[i], (quest.ID, i));
            }
        }
    }

    public bool EnsureDailySignIn(GameplayState state)
    {
        var dayNumber = (int)((_clock.GetUtcNow().ToUnixTimeSeconds() + UtcPlus8OffsetSeconds) / SecondsPerDay);
        if (state.LastSignInDayNumber == 0)
        {
            state.LastSignInDayNumber = dayNumber;
            state.SignInTotalDays = Math.Max(1u, state.SignInTotalDays);
            return true;
        }
        if (dayNumber > state.LastSignInDayNumber)
        {
            state.LastSignInDayNumber = dayNumber;
            state.SignInTotalDays++;
            return true;
        }
        return false;
    }

    public SC_Activity_List_Res GetActivityList(GameplayContext ctx) =>
        new() { ActivityList = BuildActivityList(ctx.State) };

    public ActivityList BuildActivityList(GameplayState state)
    {
        var list = new ActivityList();
        if (!_tables.TryGet("P_NewActivityTable", out _)) return list;

        var now = ScheduleTime.NowUnix(_clock);

        foreach (var row in _tables.Rows<P_NewActivityTable>().OrderBy(static r => r.SortID).ThenBy(static r => r.ID))
        {
            if (row.Invalid != 0) continue;
            if (!_schedule.TryGetActiveWindow(row.ID, now, out var window)) continue;

            var levelOk = row.LevelLock == 0 || state.TeamLevel >= row.LevelLock;
            var tasksOk = row.TaskLock.All(tid => tid == 0 || state.Quests.Finished.Contains(new(1, tid)));
            var featureOk = row.FeatureLock == 0 || state.UnlockedFeatures.Contains(row.FeatureLock);
            var unlocked = state.UnlockedActivities.Contains(row.ID) || (levelOk && tasksOk && featureOk);

            EnmActivityState activityState;
            if (unlocked)
            {
                activityState = EnmActivityState.Running;
            }
            else if (row.PreUnlockOrNot != 0)
            {
                activityState = EnmActivityState.Unlockable;
            }
            else if (row.LockDisplay != 0 && (row.ShowLock == 0 || state.TeamLevel >= row.ShowLock))
            {
                activityState = EnmActivityState.Locked;
            }
            else
            {
                continue;
            }

            // lt_CSM_A_Activity_Data.lua:292 requires EndTime > 0 for non-permanent activities.
            var wirePermanent = window.PermanentByDefault && window.EndTime >= ScheduleDefaults.PermanentThresholdUnix;
            var startTime = wirePermanent ? 0UL : (ulong)window.StartTime;
            var endTime = wirePermanent ? 0UL : (ulong)window.EndTime;

            var info = new ActivityInfo
            {
                ActivityId = row.ID,
                ActivityType = row.Type,
                StartTime = startTime,
                EndTime = endTime,
                State = activityState,
                SortId = row.SortID,
                ShowLevel = row.ShowLock,
                OpenLevel = row.LevelLock,
                CanEarlyUnlock = row.PreUnlockOrNot != 0,
                ShowPermanentInLimitedTab = row.ShowUnlimitedActivityInLimitedTab,
                LockDisplay = row.LockDisplay,
                FeatureLock = row.FeatureLock,
                RecommendTask = row.TaskRecommend != 0
                    ? new TaskIdType { TaskType = 1, TaskId = row.TaskRecommend }
                    : new TaskIdType(),
                EarlyRequiredTask = row.TaskPreUnlock != 0
                    ? new TaskIdType { TaskType = 1, TaskId = row.TaskPreUnlock }
                    : new TaskIdType()
            };

            foreach (var tid in row.TaskLock)
                if (tid != 0) info.OpenRequiredTasks.Add(new TaskIdType { TaskType = 1, TaskId = tid });

            foreach (var (itemId, count) in ParsePreviewRewards(row.RewardPreview))
                info.PreviewRewards.Add(new ItemIdCount { ItemId = itemId, Count = count });

            foreach (var entry in row.CurrencyDisplay)
            {
                var text = entry.ToStringUtf8().Trim();
                if (string.IsNullOrEmpty(text)) continue;
                var sep = text.IndexOf('=');
                if (sep > 0)
                {
                    if (uint.TryParse(text[..sep].Trim(), out var cid) && cid != 0 &&
                        uint.TryParse(text[(sep + 1)..].Trim(), out var showAdd))
                        info.DisplayCurrencies.Add(new DisplayCurrency { CurrencyId = cid, ShowAdd = showAdd });
                }
                else if (uint.TryParse(text, out var cid) && cid != 0)
                {
                    info.DisplayCurrencies.Add(new DisplayCurrency { CurrencyId = cid, ShowAdd = 0 });
                }
            }

            list.ActivityInfos.Add(info);
        }

        return list;
    }

    public SC_Activity_Unlock_Res UnlockActivity(GameplayContext ctx, CS_Activity_Unlock_Req req)
    {
        if (req.ActivityId != 0 && _schedule.IsActive(req.ActivityId))
            ctx.State.UnlockedActivities.Add(req.ActivityId);
        else
            ctx.SessionOnly = true;
        return new SC_Activity_Unlock_Res { Result = 0, ActivityId = req.ActivityId };
    }

    public SC_SignIn_Activity_Data GetSignInData(GameplayContext ctx, CS_SignIn_Activity_Data req)
    {
        var data = new SignInActivityData { ActivityId = req.ActivityId };
        if (!_schedule.IsActive(req.ActivityId))
            return new SC_SignIn_Activity_Data { Result = 0, ActivityData = data };
        if (_tables.TryGet("P_SignInActivityRewardTable", out _))
        {
            var rows = _tables.Rows<P_SignInActivityRewardTable>()
                .Where(r => r.ActivityID == req.ActivityId)
                .OrderBy(static r => r.Day)
                .ToList();
            var signedDays = Math.Min((uint)rows.Count, Math.Max(1u, ctx.State.SignInTotalDays));
            var claimed = ctx.State.ClaimedSignInDays.GetValueOrDefault(req.ActivityId);

            foreach (var row in rows)
            {
                data.SigninDatas.Add(new DaySignInData
                {
                    Day = row.Day,
                    IsSignedIn = row.Day <= signedDays,
                    HasClaimed = claimed?.Contains(row.Day) ?? false
                });
                var conf = new DayRewardConf { Day = row.Day };
                foreach (var (itemId, count) in DropService.ParseItemPairs(row.Items, '='))
                    conf.Items.Add(new ItemIdCount { ItemId = itemId, Count = count });
                data.RewardConfs.Add(conf);
            }
        }
        return new SC_SignIn_Activity_Data { Result = 0, ActivityData = data };
    }

    public SC_SignIn_Activity_Reward ClaimSignInReward(GameplayContext ctx, CS_SignIn_Activity_Reward req)
    {
        var rsp = new SC_SignIn_Activity_Reward { Result = 0, ActivityId = req.ActivityId };
        if (!_schedule.IsActive(req.ActivityId) || !_tables.TryGet("P_SignInActivityRewardTable", out _))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var rows = _tables.Rows<P_SignInActivityRewardTable>()
            .Where(r => r.ActivityID == req.ActivityId)
            .OrderBy(static r => r.Day)
            .ToList();
        if (rows.Count == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var signedDays = Math.Min((uint)rows.Count, Math.Max(1u, ctx.State.SignInTotalDays));
        if (!ctx.State.ClaimedSignInDays.TryGetValue(req.ActivityId, out var claimed))
            ctx.State.ClaimedSignInDays[req.ActivityId] = claimed = [];

        var granted = new List<(uint ItemId, uint Count)>();
        uint maxClaimedDay = 0;
        foreach (var row in rows)
        {
            if (row.Day > signedDays || !claimed.Add(row.Day)) continue;
            if (row.Day > maxClaimedDay) maxClaimedDay = row.Day;
            foreach (var (itemId, count) in DropService.ParseItemPairs(row.Items, '='))
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeSigninActivity);
                granted.Add((itemId, count));
                rsp.RewardItems.Add(new ItemIdCount { ItemId = itemId, Count = count });
            }
        }

        if (maxClaimedDay == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        rsp.Day = maxClaimedDay;
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeSigninActivity);
        return rsp;
    }

    public SC_Task_Activity_Data_Rsp GetTaskActivityData(GameplayContext ctx, CS_Task_Activity_Data_Req req)
    {
        var rsp = new SC_Task_Activity_Data_Rsp { Result = 0, ActivityId = req.ActivityId };
        if (!_schedule.IsActive(req.ActivityId) || !_tables.TryGet("P_ActivityTaskGroupTable", out _) || !_tables.TryGet("P_ActivityTaskTable", out _))
            return rsp;

        var groupIds = _tables.Rows<P_ActivityTaskGroupTable>()
            .Where(g => g.ActivityId == req.ActivityId)
            .Select(static g => g.ID)
            .ToHashSet();

        foreach (var task in _tables.Rows<P_ActivityTaskTable>().Where(t => groupIds.Contains(t.GroupId)).OrderBy(static t => t.ID))
        {
            var (progress, isFinished) = EvaluateActivityTask(ctx.State, task);
            rsp.ActivityData.Add(new TaskActivityData
            {
                ActivityTaskId = task.ID,
                Progress = progress,
                IsFinished = isFinished,
                HasClaimed = ctx.State.ClaimedActivityTasks.Contains(task.ID)
            });
        }
        return rsp;
    }

    public SC_Task_Activity_Reward_Rsp ClaimTaskActivityReward(GameplayContext ctx, CS_Task_Activity_Reward_Req req)
    {
        var rsp = new SC_Task_Activity_Reward_Rsp { Result = 0, ActivityTaskId = req.ActivityTaskId };
        if (!_tables.TryGet<P_ActivityTaskTable>(req.ActivityTaskId, out var task) || task.RewardAbandon != 0 ||
            !IsTaskActivityActive(task.GroupId))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var (_, isFinished) = EvaluateActivityTask(ctx.State, task);
        if (!isFinished || !ctx.State.ClaimedActivityTasks.Add(task.ID))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var granted = DropService.ParseItemPairs(task.Reward, '=');
        foreach (var (itemId, count) in granted)
        {
            _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeTaskActivity);
            rsp.RewardItems.Add(new ItemIdCount { ItemId = itemId, Count = count });
        }
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeTaskActivity);
        return rsp;
    }

    public SC_Task_Activity_Claim_All_Rsp ClaimAllTaskActivityRewards(GameplayContext ctx, CS_Task_Activity_Claim_All_Req req)
    {
        var rsp = new SC_Task_Activity_Claim_All_Rsp { Result = 0, ActivityId = req.ActivityId };
        if (!_schedule.IsActive(req.ActivityId) || !_tables.TryGet("P_ActivityTaskGroupTable", out _) || !_tables.TryGet("P_ActivityTaskTable", out _))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var groupIds = _tables.Rows<P_ActivityTaskGroupTable>()
            .Where(g => g.ActivityId == req.ActivityId)
            .Select(static g => g.ID)
            .ToHashSet();

        var granted = new List<(uint ItemId, uint Count)>();
        foreach (var task in _tables.Rows<P_ActivityTaskTable>().Where(t => groupIds.Contains(t.GroupId)).OrderBy(static t => t.ID))
        {
            if (task.RewardAbandon != 0) continue;
            var (_, isFinished) = EvaluateActivityTask(ctx.State, task);
            if (!isFinished || !ctx.State.ClaimedActivityTasks.Add(task.ID)) continue;
            rsp.ClaimedTaskIds.Add(task.ID);
            foreach (var (itemId, count) in DropService.ParseItemPairs(task.Reward, '='))
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeTaskActivity);
                granted.Add((itemId, count));
            }
        }

        if (rsp.ClaimedTaskIds.Count == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeTaskActivity);
        return rsp;
    }

    public SC_Sign_Gift_List_Rsp GetSignGiftList(GameplayContext ctx)
    {
        var rsp = new SC_Sign_Gift_List_Rsp { Result = 0 };
        if (!_tables.TryGet("P_CumulativeSignGiftTable", out _)) return rsp;

        var now = (ulong)_clock.GetUtcNow().ToUnixTimeSeconds();
        foreach (var gift in _tables.Rows<P_CumulativeSignGiftTable>().Where(static g => g.Invalid == 0).OrderBy(static g => g.ID))
            rsp.Gifts.Add(BuildSignGiftInfo(ctx.State, gift.ID, now));
        return rsp;
    }

    public SC_Sign_Gift_Claim_Rsp ClaimSignGift(GameplayContext ctx, CS_Sign_Gift_Claim_Req req)
    {
        var now = (ulong)_clock.GetUtcNow().ToUnixTimeSeconds();
        var info = BuildSignGiftInfo(ctx.State, req.GiftId, now);
        var rsp = new SC_Sign_Gift_Claim_Rsp { Result = 0, Gift = info };
        if (!info.Purchased || !_tables.TryGet("P_CumulativeSignGiftRewardTable", out _))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        if (!ctx.State.ClaimedSignGiftDays.TryGetValue(req.GiftId, out var claimed))
            ctx.State.ClaimedSignGiftDays[req.GiftId] = claimed = [];

        var granted = new List<(uint ItemId, uint Count)>();
        foreach (var row in _tables.Rows<P_CumulativeSignGiftRewardTable>()
                     .Where(r => r.GiftID == req.GiftId)
                     .OrderBy(static r => r.Day))
        {
            if (row.Day > info.TotalDays || !claimed.Add(row.Day)) continue;
            foreach (var (itemId, count) in DropService.ParseItemPairs(row.Items, '='))
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeSignGift);
                granted.Add((itemId, count));
                rsp.GotItems.Add(new ItemIdCount { ItemId = itemId, Count = count });
            }
        }

        if (granted.Count == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        rsp.Gift = BuildSignGiftInfo(ctx.State, req.GiftId, now);
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeSignGift);
        return rsp;
    }

    public SC_Res_Abyss_Info GetAbyssInfo(GameplayContext ctx)
    {
        var abyssData = new CmdAbyssData
        {
            CurAbyssId = ctx.State.CurAbyssId,
            CurLayer = ctx.State.CurAbyssLayer,
            CurRoom = ctx.State.CurAbyssRoom
        };
        foreach (var rec in ctx.State.AbyssRecords)
        {
            var one = new CmdOneAbyssData
            {
                AbyssId = rec.AbyssId,
                StarTotal = (uint)rec.Layers.Sum(static l => (long)l.Star),
                StarAwarded = rec.StarAwarded
            };
            foreach (var layer in rec.Layers.OrderBy(static l => l.Layer))
            {
                var lMsg = new CmdOneLayerData
                {
                    Layer = layer.Layer,
                    Star = layer.Star,
                    IsPassed = layer.IsPassed
                };
                foreach (var room in layer.Rooms)
                    lMsg.RoomList.Add(new CmdRoomInfo { RoomId = room.RoomId, FinishTime = room.FinishTime });
                one.LayerList.Add(lMsg);
            }
            abyssData.AbyssList.Add(one);
        }

        var rsp = new SC_Res_Abyss_Info { Result = 0, AbyssData = abyssData };
        var now = ScheduleTime.NowUnix(_clock);
        if (_tables.TryGet("P_AbyssTable", out _))
        {
            foreach (var row in _tables.Rows<P_AbyssTable>().OrderBy(static r => r.ID))
            {
                if (!_schedule.TryGetActiveWindow(row.ID, now, out var window)) continue;
                var wirePermanent = window.PermanentByDefault && window.EndTime >= ScheduleDefaults.PermanentThresholdUnix;
                rsp.ActiveAbyssList.Add(new CmdActiveAbyssInfo
                {
                    AbyssId = row.ID,
                    StartTime = wirePermanent ? 0u : window.StartTime,
                    EndTime = wirePermanent ? 0u : window.EndTime
                });
            }
        }
        return rsp;
    }

    public SC_Res_Abyss_Enter EnterAbyss(GameplayContext ctx, CS_Req_Abyss_Enter req)
    {
        if (!_schedule.IsActive(req.AbyssId))
        {
            ctx.SessionOnly = true;
            return new SC_Res_Abyss_Enter { Result = (int)EnmTextCode.EnmTextParamNotValid };
        }
        ctx.State.CurAbyssId = req.AbyssId;
        ctx.State.CurAbyssLayer = req.Layer;
        ctx.State.CurAbyssRoom = Math.Max(1u, req.Room);
        return new SC_Res_Abyss_Enter { Result = 0 };
    }

    private bool IsTaskActivityActive(uint groupId) =>
        _tables.TryGet<P_ActivityTaskGroupTable>(groupId, out var group) && _schedule.IsActive(group.ActivityId);

    public SC_Res_Abyss_Enter_Already EnterAbyssAlready(GameplayContext ctx) =>
        new()
        {
            Result = 0,
            AbyssId = ctx.State.CurAbyssId,
            Layer = ctx.State.CurAbyssLayer,
            Room = ctx.State.CurAbyssRoom
        };

    public SC_Res_Abyss_Progress_Update UpdateAbyssProgress(GameplayContext ctx, CS_Req_Abyss_Progress_Update req)
    {
        var rec = GetOrCreateAbyssRecord(ctx.State, req.AbyssId);
        var layer = GetOrCreateAbyssLayer(rec, req.Layer);
        var roomEntry = layer.Rooms.Find(r => r.RoomId == req.Room);
        if (roomEntry == null)
            layer.Rooms.Add(new SavedAbyssRoom { RoomId = req.Room, FinishTime = req.FinishTime });
        else if (req.FinishTime > 0 && (roomEntry.FinishTime == 0 || req.FinishTime < roomEntry.FinishTime))
            roomEntry.FinishTime = req.FinishTime;
        ctx.State.CurAbyssId = req.AbyssId;
        ctx.State.CurAbyssLayer = req.Layer;
        ctx.State.CurAbyssRoom = req.Room + 1;
        return new SC_Res_Abyss_Progress_Update
        {
            Result = 0,
            PlayId = ((ulong)req.AbyssId << 16) | ((ulong)req.Layer << 8) | req.Room
        };
    }

    public SC_Res_Abyss_Finish FinishAbyss(GameplayContext ctx, CS_Req_Abyss_Finish req)
    {
        var finishedLayer = ctx.State.CurAbyssLayer;
        var rec = GetOrCreateAbyssRecord(ctx.State, req.AbyssId);
        var layer = GetOrCreateAbyssLayer(rec, finishedLayer);
        var curStar = 0u;
        if (req.IsWin)
        {
            curStar = Math.Min(3u, (uint)req.TaskFinish.Count);
            layer.IsPassed = true;
            if (curStar > layer.Star) layer.Star = curStar;
        }
        var totalStar = (uint)rec.Layers.Sum(static l => (long)l.Star);
        ctx.State.CurAbyssId = 0;
        ctx.State.CurAbyssLayer = 0;
        ctx.State.CurAbyssRoom = 0;
        return new SC_Res_Abyss_Finish
        {
            Result = 0,
            AbyssId = req.AbyssId,
            Layer = finishedLayer,
            CurStar = curStar,
            LayerStar = layer.Star,
            AbyssStar = totalStar
        };
    }

    public SC_Res_Abyss_Star_Award ClaimAbyssStarAward(GameplayContext ctx, CS_Req_Abyss_Star_Award req)
    {
        var rec = GetOrCreateAbyssRecord(ctx.State, req.AbyssId);
        var totalStars = (uint)rec.Layers.Sum(static l => (long)l.Star);
        var rsp = new SC_Res_Abyss_Star_Award { Result = 0, AbyssId = req.AbyssId, StarCount = rec.StarAwarded };
        if (!_tables.TryGet("P_AbyssRewardTable", out _))
        {
            ctx.SessionOnly = true;
            return rsp;
        }

        var granted = new List<(uint ItemId, uint Count)>();
        foreach (var row in _tables.Rows<P_AbyssRewardTable>()
                     .Where(r => r.AbyssID == req.AbyssId && r.Star > rec.StarAwarded && r.Star <= totalStars)
                     .OrderBy(static r => r.Star))
        {
            rec.StarAwarded = row.Star;
            foreach (var (itemId, count) in _drops.ResolveDrop(row.Drop))
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeAbyssStarReward);
                granted.Add((itemId, count));
                rsp.AwardList.Add(new CmdItem { ItemId = itemId, ItemNum = count });
            }
        }

        rsp.StarCount = rec.StarAwarded;
        if (granted.Count == 0)
        {
            ctx.SessionOnly = true;
            return rsp;
        }
        DropService.PushAwardShow(ctx, granted, EnmItemReason.EnmItemChangeAbyssStarReward);
        return rsp;
    }

    private SignGiftInfo BuildSignGiftInfo(GameplayState state, uint giftId, ulong now)
    {
        var rows = _tables.TryGet("P_CumulativeSignGiftRewardTable", out _)
            ? _tables.Rows<P_CumulativeSignGiftRewardTable>().Where(r => r.GiftID == giftId).OrderBy(static r => r.Day).ToList()
            : [];
        var maxDay = rows.Count > 0 ? rows[^1].Day : 1u;
        var claimed = state.ClaimedSignGiftDays.GetValueOrDefault(giftId);
        var info = new SignGiftInfo
        {
            GiftId = giftId,
            OnShelfTime = now - 7UL * SecondsPerDay,
            PurchaseEndTime = now + 90UL * SecondsPerDay,
            TakeDownTime = now + 105UL * SecondsPerDay,
            Purchased = false,
            TotalDays = Math.Min(maxDay, Math.Max(1u, state.SignInTotalDays))
        };
        foreach (var row in rows)
        {
            var elem = new SignGiftRewardElem
            {
                Day = row.Day,
                Claimed = claimed?.Contains(row.Day) ?? false
            };
            foreach (var (itemId, count) in DropService.ParseItemPairs(row.Items, '='))
                elem.Items.Add(new ItemIdCount { ItemId = itemId, Count = count });
            info.Rewards.Add(elem);
        }
        return info;
    }

    private (uint Progress, bool IsFinished) EvaluateActivityTask(GameplayState state, P_ActivityTaskTable task)
    {
        var need = task.NeedCount > uint.MaxValue ? uint.MaxValue : (uint)Math.Max(1UL, task.NeedCount);
        uint progress = task.SubType switch
        {
            3 => state.TeamLevel,
            4 => TryParseFirstArg(task, out var questId) && state.Quests.Finished.Contains(new(1, questId)) ? need : 0u,
            5 => TryParseFirstArg(task, out var stepId) && IsMainQuestStepCompleted(state, stepId) ? need : 0u,
            10 => TryParseFirstArg(task, out var charId)
                ? (charId == 0
                    ? (uint)state.Characters.Owned.Count
                    : (state.Characters.Owned.Values.Any(c => c.CharacterId == charId) ? 1u : 0u))
                : 0u,
            _ => task.RewardAbandon == 0 && task.NeedCount == 0 ? need : 0u
        };

        if (task.RewardAbandon != 0)
            return (Math.Min(progress, need), false);

        progress = Math.Min(progress, need);
        return (progress, progress >= need);
    }

    private bool IsMainQuestStepCompleted(GameplayState state, ulong stepId)
    {
        if (!_mainStepToQuest.TryGetValue(stepId, out var info)) return false;
        if (state.Quests.Finished.Contains(new(1, info.QuestId))) return true;
        var active = state.Quests.Active.Find(t => t.Key == new QuestKey(1, info.QuestId));
        if (active == null || !_tables.TryGet<P_TasksList_QuestMain>(info.QuestId, out var q)) return false;
        var curIdx = q.Steps.IndexOf(active.Step);
        return curIdx > info.StepIndex;
    }

    public SC_ChallengeStage_Data_Rsp GetChallengeStageData(CS_ChallengeStage_Data_Req req)
    {
        var rsp = new SC_ChallengeStage_Data_Rsp { Result = 0, ActivityId = req.ActivityId };
        if (!_schedule.TryGetActiveWindow(req.ActivityId, ScheduleTime.NowUnix(_clock), out var window))
            return rsp;

        if (_tables.TryGet("P_ChallengeStageActivityLevel", out _))
        {
            foreach (var row in _tables.Rows<P_ChallengeStageActivityLevel>()
                         .Where(r => r.ActivityID == req.ActivityId)
                         .OrderBy(static r => r.ID))
            {
                rsp.LevelDatas.Add(new ChallengeStageLevelData
                {
                    LevelId = row.ID,
                    UnlockTime = window.StartTime + (ulong)row.UnlockAfterStartDay * 86400UL + row.UnlockAddSeconds
                });
            }
        }

        if (_tables.TryGet("P_ChallengeStageActivityReward", out _))
        {
            foreach (var row in _tables.Rows<P_ChallengeStageActivityReward>()
                         .Where(r => r.ActivityID == req.ActivityId)
                         .OrderBy(static r => r.ID))
            {
                rsp.RewardStates.Add(new ChallengeStageRewardInfo { RewardId = row.ID });
            }
        }

        return rsp;
    }

    private static List<(uint ItemId, uint Count)> ParsePreviewRewards(IEnumerable<ByteString> entries)
    {
        var tokens = new List<uint>();
        foreach (var entry in entries)
        {
            if (entry.IsEmpty) continue;
            var parts = entry.ToStringUtf8().Split(['#', '='],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (uint.TryParse(part, out var value))
                    tokens.Add(value);
            }
        }

        var result = new List<(uint ItemId, uint Count)>(tokens.Count / 2);
        for (var i = 0; i + 1 < tokens.Count; i += 2)
        {
            if (tokens[i] > 0)
                result.Add((tokens[i], tokens[i + 1]));
        }
        return result;
    }

    private static bool TryParseFirstArg(P_ActivityTaskTable task, out uint value)
    {
        value = 0;
        return task.Args.Count > 0 && uint.TryParse(task.Args[0].ToStringUtf8().Trim(), out value);
    }

    private static SavedAbyssRecord GetOrCreateAbyssRecord(GameplayState state, uint abyssId)
    {
        var rec = state.AbyssRecords.Find(r => r.AbyssId == abyssId);
        if (rec == null)
        {
            rec = new SavedAbyssRecord { AbyssId = abyssId };
            state.AbyssRecords.Add(rec);
        }
        return rec;
    }

    private static SavedAbyssLayer GetOrCreateAbyssLayer(SavedAbyssRecord rec, uint layerIndex)
    {
        var layer = rec.Layers.Find(l => l.Layer == layerIndex);
        if (layer == null)
        {
            layer = new SavedAbyssLayer { Layer = layerIndex };
            rec.Layers.Add(layer);
        }
        return layer;
    }
}
