using System.Globalization;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.World;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed class GlobalEventEvaluator
{
    private readonly Dictionary<ulong, List<(uint TaskType, uint TaskId, int Index)>> _stepOwners = [];
    private readonly Dictionary<(uint TaskType, uint TaskId, ulong StepId), int> _stepIndex = [];
    private readonly Dictionary<ulong, (uint GroupId, uint TypeId)> _dungeonMeta = [];
    private readonly Dictionary<uint, uint> _dungeonTypeToKind = [];
    private readonly Dictionary<uint, uint> _charRarity = [];
    private readonly Dictionary<uint, uint> _motiveRarity = [];
    private readonly Dictionary<uint, uint> _motiveType = [];
    private readonly Dictionary<uint, (uint NodeId, uint Level)> _worldSkillNodeLevels = [];

    public GlobalEventEvaluator(ITableManager tables)
    {
        if (tables.TryGet("P_TasksList_QuestMain", out _))
        {
            foreach (var task in tables.Rows<P_TasksList_QuestMain>())
                IndexTaskSteps(1, task.ID, task.Steps);
        }
        if (tables.TryGet("P_TasksList_POIQuest", out _))
        {
            foreach (var task in tables.Rows<P_TasksList_POIQuest>())
                IndexTaskSteps(2, task.ID, task.Steps);
        }
        if (tables.TryGet("P_TasksList", out _))
        {
            foreach (var row in tables.Rows("P_TasksList"))
            {
                if (!row.TryGet<uint>("ID", out var id) || !row.Has("Steps")) continue;
                var tt = row.TryGet<int>("Type", out var t) && t > 0 ? (uint)t : 1u;
                var steps = row.GetList<ulong>("Steps");
                if (steps != null) IndexTaskSteps(tt, id, steps);
            }
        }
        if (tables.TryGet("P_RepeatableDungeonsTable", out _))
        {
            foreach (var row in tables.Rows<P_RepeatableDungeonsTable>())
                _dungeonMeta[row.ID] = (row.DungeonGroupID, row.DungeonTypeID);
        }
        if (tables.TryGet("P_DungeonsTypeTable", out _))
        {
            foreach (var row in tables.Rows<P_DungeonsTypeTable>())
                _dungeonTypeToKind[row.ID] = row.Type;
        }
        if (tables.TryGet("P_CharacterTable", out _))
        {
            foreach (var row in tables.Rows("P_CharacterTable"))
            {
                if (!row.TryGet<uint>("ID", out var id)) continue;
                if (row.TryGet<uint>("Quality", out var q) || row.TryGet<uint>("Rarity", out q))
                    _charRarity[id] = q;
            }
        }
        if (tables.TryGet("P_MotiveTable", out _))
        {
            foreach (var row in tables.Rows("P_MotiveTable"))
            {
                if (!row.TryGet<uint>("ID", out var id)) continue;
                if (row.TryGet<uint>("Quality", out var q) || row.TryGet<uint>("Rarity", out q))
                    _motiveRarity[id] = q;
                if (row.TryGet<uint>("Type", out var mt))
                    _motiveType[id] = mt;
            }
        }
        if (tables.TryGet("P_WorldSkillTreeNodeLevelTable", out _))
        {
            foreach (var row in tables.Rows<P_WorldSkillTreeNodeLevelTable>())
                if (row.ID != 0 && row.NodeID != 0)
                    _worldSkillNodeLevels[row.ID] = (row.NodeID, Math.Max(1u, row.Level));
        }
    }

    private void IndexTaskSteps(uint taskType, uint taskId, IReadOnlyList<ulong> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var stepId = steps[i];
            if (_stepIndex.ContainsKey((taskType, taskId, stepId))) continue;
            _stepIndex[(taskType, taskId, stepId)] = i;
            if (!_stepOwners.TryGetValue(stepId, out var owners))
                _stepOwners[stepId] = owners = [];
            owners.Add((taskType, taskId, i));
        }
    }

    public bool IsStepCompleted(GameplayState state, ulong stepId)
    {
        if (!_stepOwners.TryGetValue(stepId, out var owners)) return false;
        foreach (var (taskType, taskId, idx) in owners)
        {
            var key = new QuestKey(taskType, taskId);
            if (state.Quests.Finished.Contains(key)) return true;
            if (state.Quests.Active.Any(t => t.Key == key &&
                _stepIndex.TryGetValue((taskType, taskId, t.Step), out var cur) && cur > idx))
                return true;
        }
        return false;
    }

    public bool IsStepReached(GameplayState state, ulong stepId)
    {
        if (!_stepOwners.TryGetValue(stepId, out var owners)) return false;
        foreach (var (taskType, taskId, idx) in owners)
        {
            var key = new QuestKey(taskType, taskId);
            if (state.Quests.Finished.Contains(key)) return true;
            if (state.Quests.Active.Any(t => t.Key == key && t.Activated &&
                _stepIndex.TryGetValue((taskType, taskId, t.Step), out var cur) && cur >= idx))
                return true;
        }
        return false;
    }

    public (ulong Progress, bool Satisfied) Evaluate(
        GameplayState state,
        RegionProgressService? regions,
        int subType,
        IReadOnlyList<string> args,
        ulong needCount,
        bool isUnlockClause = false)
    {
        var target = Math.Max(1UL, needCount);
        ulong progress;
        switch (subType)
        {
            case 0:
                return (1UL, true);

            case 1: // GES_RoleLvUp: needCount characters at level >= args[0]
            {
                var reqLv = ParseUInt(args, 0, 1);
                progress = (ulong)state.Characters.Owned.Values.Count(c => c.Level >= reqLv);
                break;
            }
            case 2: // GES_WorldLv
                progress = state.WorldLevel;
                if (isUnlockClause && args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var wl) && needCount <= 1)
                    target = wl;
                break;

            case 3: // GES_PlayerLv
                progress = state.TeamLevel;
                if (isUnlockClause && args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) && needCount <= 1)
                    target = pl;
                break;

            case 4: // GES_Task
            {
                if (args.Count >= 2 && TryParseUInt(args[0], out var tt) && TryParseUInt(args[1], out var tid2))
                    progress = state.Quests.Finished.Contains(new(tt, tid2)) ? 1UL : 0UL;
                else if (args.Count >= 1 && TryParseUInt(args[0], out var tid))
                    progress = state.Quests.Finished.Any(k => k.Id == tid) ? 1UL : 0UL;
                else
                    progress = 0UL;
                break;
            }
            case 5: // GES_TaskStep
                progress = args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid) &&
                           IsStepCompleted(state, sid) ? 1UL : 0UL;
                break;

            case 6: // GES_AddItemType
            case 25: // GES_CollectItemType
            case 67: // GES_AddItemCount
            case 166: // GES_AddItemShowType
                progress = CheckEventTrigger(state, subType, args)
                    ? target
                    : (ulong)state.CollectedWorldObjects.Count;
                break;

            case 7: // GES_AddMotiveType
            {
                var reqType = ParseUInt(args, 0, 0);
                progress = reqType == 0
                    ? (ulong)state.Motives.Owned.Count
                    : (ulong)state.Motives.Owned.Values.Count(m => _motiveType.GetValueOrDefault(m.MotiveId) == reqType);
                break;
            }
            case 8: // GES_AddMotiveRare
            {
                var reqRare = ParseUInt(args, 0, 0);
                progress = (ulong)state.Motives.Owned.Values.Count(m => _motiveRarity.GetValueOrDefault(m.MotiveId) >= reqRare);
                break;
            }
            case 9: // GES_AddHouse
            {
                var houseId = ParseUInt(args, 0, 0);
                progress = houseId != 0 && state.Houses.TryGetValue(houseId, out var h) && h.Owned ? 1UL : 0UL;
                break;
            }
            case 10: // GES_DungeonCount
            {
                if (args.Count > 0)
                {
                    ulong sum = 0;
                    foreach (var a in args)
                        if (ulong.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var did))
                            sum += state.DungeonPassCounts.GetValueOrDefault(did);
                    progress = sum;
                }
                else
                {
                    ulong sum = 0;
                    foreach (var v in state.DungeonPassCounts.Values) sum += v;
                    progress = sum;
                }
                break;
            }
            case 11: // GES_PassDayFromLaunch
                progress = Math.Max(1UL, state.SignInTotalDays);
                break;

            case 12: // GES_PointRange
            case 16: // GES_StartBattle
            case 112: // GES_StartBattleField
            case 123: // GES_InteractRangeDuct
            case 155: // GES_EnterFlyState
                progress = CheckEventTrigger(state, subType, args) ? target : 0UL;
                break;

            case 15: // GES_Guide
            {
                if (args.Count == 0) { progress = 0; break; }
                var hit = CheckEventTrigger(state, 15, args) ||
                          (TryParseUInt(args[0], out var gid) &&
                           (state.Quests.Finished.Contains(new(2, gid)) ||
                            state.CompletedRookieGuides.Contains(gid) ||
                            state.ReadGuides.Contains(gid)));
                progress = hit ? 1UL : 0UL;
                break;
            }
            case 21: // GES_PlayerLogin
            case 138: // GES_PlayerLoginDays
                progress = Math.Max(1UL, state.SignInTotalDays);
                break;

            case 22: // GES_StaminaCost
            case 143: // GES_StaminaCostTotal
                progress = state.TotalStaminaSpent;
                break;

            case 23: // GES_DungeonTypeCount
            {
                var reqKind = ParseUInt(args, 0, 0);
                ulong sum = 0;
                foreach (var (did, cnt) in state.DungeonPassCounts)
                {
                    if (reqKind == 0 || (args.Count > 0 && args[0].Contains('.')))
                    {
                        sum += cnt;
                    }
                    else if (_dungeonMeta.TryGetValue(did, out var meta) &&
                             _dungeonTypeToKind.GetValueOrDefault(meta.TypeId) == reqKind)
                    {
                        sum += cnt;
                    }
                }
                progress = sum;
                break;
            }
            case 27: // GES_TeleportPoint
                progress = args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tp) &&
                           state.UnlockedTeleports.Contains(tp) ? 1UL : 0UL;
                break;

            case 28: // GES_WantedPosterFinish / Abyss Layer / RookieGuide
            {
                if (args.Count > 0 && TryParseUInt(args[0], out var id))
                {
                    var abyssHit = state.AbyssRecords.Any(r =>
                        r.Layers.Any(l => l.IsPassed && (l.Layer == id || r.AbyssId * 100 + l.Layer == id || r.AbyssId * 1000 + l.Layer == id)));
                    progress = (abyssHit || state.CompletedRookieGuides.Contains(id) || state.WantedPassedIds.Contains(id) ||
                                CheckEventTrigger(state, 28, args)) ? 1UL : 0UL;
                }
                else
                {
                    progress = (ulong)state.WantedPassedIds.Count + state.WantedFinishCount;
                }
                break;
            }
            case 29: // GES_AddHouseAny
            case 137: // GES_InteriorBuyHouse
                progress = Math.Max((ulong)state.Houses.Values.Count(h => h.Owned), state.HouseInvestCount);
                break;

            case 30: // GES_SubRegionProgress
            case 38: // GES_Exploration
            {
                if (args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sr) && regions != null)
                    progress = regions.BuildSubRegionProgress(state, sr).CurProgress / 100UL;
                else
                    progress = 0UL;
                break;
            }
            case 31: // GES_Compose
                progress = state.ComposeCount;
                break;

            case 32: // GES_EquipLevelUp
                progress = state.EquipRefineCount;
                break;

            case 33: // GES_ExposeSucc
                progress = state.ExposeSuccessCount;
                break;

            case 34: // GES_CollectStatic
            case 43: // GES_CollectSubRegionBox
            case 139: // GES_OpenTreasureBoxTotal
                progress = (ulong)state.CollectedWorldObjects.Count;
                break;

            case 35: // GES_MotiveLvUp
            {
                var reqLv = ParseUInt(args, 0, 1);
                progress = (ulong)state.Motives.Owned.Values.Count(m => m.Level >= reqLv);
                break;
            }
            case 36: // GES_EquipMotiveRare
            {
                var reqRare = ParseUInt(args, 0, 1);
                progress = (ulong)state.Characters.Owned.Values.Count(c =>
                    c.MotiveUniqId != 0 &&
                    state.Motives.Owned.TryGetValue(c.MotiveUniqId, out var m) &&
                    _motiveRarity.GetValueOrDefault(m.MotiveId, 4u) >= reqRare);
                break;
            }
            case 37: // GES_AccumulativedTeleportPoint
                progress = (ulong)state.UnlockedTeleports.Count;
                break;

            case 39: // GES_ShopBuy
                progress = state.TotalShopBuyCount;
                break;

            case 40: // GES_TalentCount
            {
                var minNodes = ParseUInt(args, 0, 1);
                progress = (ulong)state.Characters.Owned.Values.Count(c => c.Talents.Values.Count(v => v > 0) >= minNodes);
                break;
            }
            case 41: // GES_NewbieStage
                progress = state.ClaimedNewbieStages.Contains(ParseUInt(args, 0, 0)) ? 1UL : 0UL;
                break;

            case 44: // GES_FinishTaskCount
            {
                if (args.Count > 0 && TryParseUInt(args[0], out var ftid) && ftid > 0)
                    progress = state.Quests.Finished.Any(k => k.Id == ftid) ? 1UL : 0UL;
                else
                    progress = (ulong)state.Quests.Finished.Count;
                break;
            }
            case 46: // GES_UnlockWindRoad
                progress = (ulong)state.UnlockedWindRoads.Count;
                break;

            case 47: // GES_AddCharacterRare
            {
                var reqRare = ParseUInt(args, 0, 1);
                progress = (ulong)state.Characters.Owned.Values.Count(c => _charRarity.GetValueOrDefault(c.CharacterId, 4u) >= reqRare);
                break;
            }
            case 48: // GES_FirstTalentLevelUp
                progress = state.Characters.Owned.Values.Any(c => c.Talents.Values.Any(v => v > 1)) ? 1UL : 0UL;
                break;

            case 49: // GES_FirstCharacterBreakLevelUp
                progress = state.Characters.Owned.Values.Any(c => c.BreakLevel > 0) ? 1UL : 0UL;
                break;

            case 50: // GES_FirstMotiveBreakLevelUp
                progress = state.Motives.Owned.Values.Any(m => m.BreakLevel > 0) ? 1UL : 0UL;
                break;

            case 51: // GES_FirstMotiveLevelUp
                progress = state.Motives.Owned.Values.Any(m => m.Level > 1) ? 1UL : 0UL;
                break;

            case 52: // GES_CaseEnding
            case 127: // GES_CaseTypeAnyEnding
            case 128: // GES_CaseTypeMultiAnyEnding
            {
                var hit = args.Any(a => TryParseUInt(a, out var cid) &&
                                        (state.PublishedCases.Contains(cid) ||
                                         (state.Quests.Cases.TryGetValue(cid, out var cp) && cp.Completed.Count > 0)));
                progress = hit ? 1UL : 0UL;
                break;
            }
            case 54: // GES_GainMainEquip
            case 55: // GES_GainSubEquip
                progress = (ulong)state.Equipments.Count;
                break;

            case 56: // GES_AbyssTotalStar
                progress = (ulong)state.AbyssRecords.Sum(r => (long)r.Layers.Sum(l => l.Star));
                break;

            case 57: // GES_AbyssLayerPassCount
                progress = (ulong)state.AbyssRecords.Sum(r => r.Layers.Count(l => l.IsPassed));
                break;

            case 58: // GES_UnlockFeature
                progress = args.Count > 0 && TryParseUInt(args[0], out var fid) &&
                           state.UnlockedFeatures.Contains(fid) ? 1UL : 0UL;
                break;

            case 59: // GES_RookieGuideStart
                progress = args.Count > 0 && TryParseUInt(args[0], out var rg1) &&
                           (state.StartedRookieGuides.Contains(rg1) || state.CompletedRookieGuides.Contains(rg1)) ? 1UL : 0UL;
                break;

            case 60: // GES_RookieGuideComplete
                progress = args.Count > 0 && TryParseUInt(args[0], out var rg2) &&
                           state.CompletedRookieGuides.Contains(rg2) ? 1UL : 0UL;
                break;

            case 61: // GES_HasCharacter
                progress = args.Count > 0 && TryParseUInt(args[0], out var cid61) &&
                           state.Characters.Owned.Values.Any(c => c.CharacterId == cid61) ? 1UL : 0UL;
                break;

            case 63: // GES_UnlockSubRegion
                progress = args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var usr) &&
                           state.UnlockedSubRegions.Contains(usr) ? 1UL : 0UL;
                break;

            case 64: // GES_HuntFinish
            case 173: // GES_HuntFinishIncr
                progress = state.HuntFinishCount;
                break;

            case 65: // GES_IntelCenterLv
                progress = state.IntelLevel;
                break;

            case 68: // GES_UrbanMemoryLv
            {
                var umId = ParseUInt(args, 0, 1001);
                progress = state.UrbanMemories.GetValueOrDefault(umId)?.Level ?? 0;
                break;
            }
            case 70: // GES_AffinityLevelCharCount
            {
                var reqLv = ParseUInt(args, 0, 1);
                progress = (ulong)state.Affinities.Values.Count(a => a.Level >= reqLv);
                break;
            }
            case 72: // GES_AffinityGiftCharCount
            case 75: // GES_AffinityGiftCount
            case 124: // GES_AffinityGiftDailyCount
                progress = (ulong)state.Affinities.Values.Sum(a => (long)a.TotalGiftCount);
                break;

            case 73: // GES_AffinityAssistantPosCount
                progress = (ulong)state.Affinities.Values.Count(a => a.AssistantPos != 0);
                break;

            case 78: // GES_AcceptTask
            {
                if (args.Count > 0 && TryParseUInt(args[0], out var atid))
                    progress = (state.Quests.Active.Any(a => a.Key.Id == atid) ||
                                state.Quests.Finished.Any(k => k.Id == atid)) ? 1UL : 0UL;
                else
                    progress = 0UL;
                break;
            }
            case 79: // GES_AcceptTaskStep
                progress = args.Count > 0 && ulong.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rsid) &&
                           IsStepReached(state, rsid) ? 1UL : 0UL;
                break;

            case 81: // GES_AllSubEquipLevelCharCount
            {
                var byOwner = state.Equipments.Values
                    .Where(e => e.OwnerCharUid != 0)
                    .GroupBy(e => e.OwnerCharUid)
                    .Count(g => g.Count() >= 4);
                progress = (ulong)byOwner;
                break;
            }
            case 94: // GES_BalatroLevelPassCount
            case 174: // GES_BalatroLevelPassIncr
                progress = state.BalatroPassCount;
                break;

            case 105: // GES_AffinityCoupleActionCount
                progress = (ulong)state.Affinities.Values.Sum(a => a.CompletedCoupleActionIds.Count);
                break;

            case 106: // GES_CoffeeFinishLevel
                progress = state.CoffeeFinishCount;
                break;

            case 108: // GES_DungeonTypeIdCount
            case 109: // GES_DungeonTypeIdFirstPassCount
            {
                var typeId = ParseUInt(args, 0, 0);
                ulong sum = 0;
                foreach (var (did, cnt) in state.DungeonPassCounts)
                    if (typeId == 0 || (_dungeonMeta.TryGetValue(did, out var meta) && meta.TypeId == typeId))
                        sum += subType == 109 ? 1UL : cnt;
                progress = sum;
                break;
            }
            case 110: // GES_HouseTargetGroupFinish
                progress = (ulong)state.ClaimedHouseTargetGroups.Count;
                break;

            case 113: // GES_ClaimHouseIncome
                progress = state.HouseIncomeClaimCount;
                break;

            case 129: // GES_WorldSkillNodeLevel (Args[0] is P_WorldSkillTreeNodeLevelTable.ID, e.g. 10011 -> NodeID=1001, Lv=1)
            {
                if (args.Count > 0 && TryParseUInt(args[0], out var argId))
                {
                    var matched = _worldSkillNodeLevels.TryGetValue(argId, out var req)
                        ? state.WorldSkillTrees.Values.Any(t => t.GetValueOrDefault(req.NodeId) >= req.Level)
                        : state.WorldSkillTrees.Values.Any(t => t.GetValueOrDefault(argId) >= 1);
                    progress = (matched || state.ReadGuides.Contains(argId) || CheckEventTrigger(state, 129, args)) ? 1UL : 0UL;
                }
                else
                {
                    progress = 0UL;
                }
                break;
            }
            case 144: // GES_AbyssHighestLayer
                progress = state.AbyssRecords.Count == 0
                    ? 0UL
                    : (ulong)state.AbyssRecords.SelectMany(r => r.Layers).Where(l => l.IsPassed).Select(l => l.Layer).DefaultIfEmpty(0u).Max();
                break;

            case 145: // GES_DailyMissionActivePoint
                progress = state.DailyActivePoint;
                break;

            case 153: // GES_AffinityMemoirCount
                progress = (ulong)state.MemoirEvents.Count;
                break;

            case 154: // GES_ActiveConstellationCount
                progress = (ulong)state.Characters.Owned.Values.Sum(c => c.Points.Count);
                break;

            case 158: // GES_HorseRaceFinish
                progress = state.HorseRaceFinishCount;
                break;

            case 160: // GES_MainEquipEnchantCount
                progress = state.EquipEnchantCount;
                break;

            case 161: // GES_GuideGroup
                progress = args.Count > 0 &&
                           (CheckEventTrigger(state, 161, args) ||
                            (TryParseUInt(args[0], out var gg) &&
                             (state.CompletedRookieGuides.Contains(gg) || state.ReadGuides.Contains(gg)))) ? 1UL : 0UL;
                break;

            default:
                progress = CheckEventTrigger(state, subType, args) ? target : 0UL;
                break;
        }

        var satisfied = needCount == 0 || progress >= target;
        return (progress, satisfied);
    }

    private static bool CheckEventTrigger(GameplayState state, int subType, IReadOnlyList<string> args) =>
        args.Count > 0
            ? state.TriggeredProgressEvents.Contains($"{subType}:{args[0]}")
            : state.TriggeredProgressEvents.Contains($"{subType}:");

    private static uint ParseUInt(IReadOnlyList<string> args, int index, uint fallback) =>
        index < args.Count && TryParseUInt(args[index], out var val) ? val : fallback;

    private static bool TryParseUInt(string text, out uint val)
    {
        if (uint.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out val))
            return true;
        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0)
        {
            val = (uint)Math.Round(d);
            return true;
        }
        val = 0;
        return false;
    }
}
