using System.Globalization;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.World;

public sealed class RegionProgressService
{
    private const ulong BigWorldContainerMapId = 100001001001;
    private const ulong MorgueDockSubRegionId = 100001001002;
    private const uint ChapterOneUnlockStepQuestId = 11002;
    private const ulong ChapterOneUnlockSubRegionStepId = 110020350;

    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly List<RegionDef> _regions = [];
    private readonly HashSet<ulong> _validSubRegions = [];
    private readonly Dictionary<ulong, uint> _subRegionToRegion = [];
    private readonly Dictionary<ulong, SubRegionDef> _subRegionDefs = [];
    private readonly List<(uint SafetyVal, uint LevelId)> _securityLevels = [];
    private readonly Dictionary<ulong, RewardTierDef[]> _rewardsBySubRegion = [];
    private readonly Dictionary<uint, (uint TemplateId, ulong[] SubRegions)> _collectObjInfo = [];
    private readonly Dictionary<ulong, ulong> _mapToGroundSubRegion = [];
    private readonly Dictionary<ulong, ulong> _sewerWorldToGroundSubRegion = [];
    private readonly Dictionary<ulong, List<(ulong Id, ulong TemplateId)>> _teleportsBySubRegion = [];
    private readonly Dictionary<ulong, ulong> _teleportSubRegion = [];
    private readonly Dictionary<ulong, List<ulong>> _clusterToTeleports = [];
    private readonly Dictionary<uint, ulong> _defaultSavepointSubRegionByWorld = [];
    private readonly Dictionary<uint, List<ulong>> _poiToSubRegions = [];
    private readonly Dictionary<uint, List<ulong>> _observeToSubRegions = [];
    private readonly List<ulong> _quest11002Steps = [];

    private sealed record RegionDef(uint RegionId, ulong[] SubRegionIds);
    private sealed record SequenceDef(uint SequenceId, uint Type, uint Weight, bool IsTask, uint ParamNum, HashSet<ulong> ParamIds);
    private sealed record SubRegionDef(ulong SubRegionId, uint RegionId, SequenceDef[] Sequences);
    private sealed record RewardTierDef(uint Threshold, uint DropId, (uint ItemId, uint Count)[] FallbackItems);

    public RegionProgressService(ITableManager tables, DropService drops)
    {
        _tables = tables;
        _drops = drops;

        if (tables.TryGet("P_SubRegionTable", out _))
        {
            foreach (var sr in tables.Rows<P_SubRegionTable>())
                _validSubRegions.Add(sr.ID);
        }

        if (tables.TryGet("P_RegionTable", out _))
        {
            foreach (var region in tables.Rows<P_RegionTable>().OrderBy(static r => r.ID))
            {
                var regionId = checked((uint)region.ID);
                var subs = region.SubRegionID.Where(_validSubRegions.Contains).ToArray();
                _regions.Add(new RegionDef(regionId, subs));
                foreach (var srId in subs)
                    _subRegionToRegion[srId] = regionId;
            }
        }

        var typeRegistry = new Dictionary<uint, (uint Weight, bool IsTask)>();
        if (tables.TryGet("P_RegionProgressTypeRegistTable", out _))
        {
            foreach (var reg in tables.Rows<P_RegionProgressTypeRegistTable>())
                typeRegistry[reg.ID] = (reg.Weight, reg.IsTask != 0);
        }

        var progressSheets = new Dictionary<string, Dictionary<ulong, uint[]>>(StringComparer.OrdinalIgnoreCase);
        var sequenceSheets = new Dictionary<string, Dictionary<uint, RawSequence>>(StringComparer.OrdinalIgnoreCase);
        LoadProgressSheets(progressSheets);
        LoadSequenceSheets(sequenceSheets);

        if (tables.TryGet("C_SubRegionConfigReadTarget", out var cfgTable))
        {
            foreach (var row in cfgTable.Rows)
            {
                if (!row.TryGet<ulong>("ID", out var subRegionId) || !_validSubRegions.Contains(subRegionId))
                    continue;
                var progressSheetName = row.GetText("RegionProgressSheet");
                var sequenceSheetName = row.GetText("RegionSequenceSheet");
                if (!progressSheets.TryGetValue(progressSheetName, out var progressMap) ||
                    !progressMap.TryGetValue(subRegionId, out var seqIds) ||
                    !sequenceSheets.TryGetValue(sequenceSheetName, out var seqMap))
                    continue;

                var sequences = new List<SequenceDef>(seqIds.Length);
                foreach (var seqId in seqIds)
                {
                    if (!seqMap.TryGetValue(seqId, out var raw)) continue;
                    var (weight, isTask) = typeRegistry.GetValueOrDefault(raw.Type, (1u, false));
                    sequences.Add(new SequenceDef(seqId, raw.Type, weight, isTask, raw.ParamNum, raw.ParamIds));
                    if (isTask)
                    {
                        foreach (var paramId in raw.ParamIds)
                        {
                            var poiId = checked((uint)paramId);
                            if (!_poiToSubRegions.TryGetValue(poiId, out var list))
                                _poiToSubRegions[poiId] = list = [];
                            if (!list.Contains(subRegionId))
                                list.Add(subRegionId);
                        }
                    }
                    else if (raw.Type == 11)
                    {
                        foreach (var paramId in raw.ParamIds)
                        {
                            if (paramId > uint.MaxValue) continue;
                            var obsId = (uint)paramId;
                            if (!_observeToSubRegions.TryGetValue(obsId, out var list))
                                _observeToSubRegions[obsId] = list = [];
                            if (!list.Contains(subRegionId))
                                list.Add(subRegionId);
                        }
                    }
                }
                if (_subRegionToRegion.TryGetValue(subRegionId, out var regionId))
                    _subRegionDefs[subRegionId] = new SubRegionDef(subRegionId, regionId, [.. sequences]);
            }
        }

        if (tables.TryGet("P_RegionalSecurityLevel", out _))
        {
            foreach (var row in tables.Rows<P_RegionalSecurityLevel>().OrderByDescending(static r => r.SafetyVal))
                _securityLevels.Add((row.SafetyVal, checked((uint)row.ID)));
        }

        var rewardDataById = new Dictionary<uint, RewardTierDef>();
        if (tables.TryGet("P_RegionRewardDataTable", out _))
        {
            foreach (var row in tables.Rows<P_RegionRewardDataTable>())
            {
                var count = Math.Min(row.RewardlD.Count, row.RewardNum.Count);
                var fallback = new (uint ItemId, uint Count)[count];
                for (var i = 0; i < count; i++)
                    fallback[i] = (row.RewardlD[i], row.RewardNum[i]);
                rewardDataById[row.ID] = new RewardTierDef(row.PrograssValue, row.DropID, fallback);
            }
        }

        if (tables.TryGet("P_RegionRewardTable", out _))
        {
            foreach (var row in tables.Rows<P_RegionRewardTable>())
            {
                var tiers = new List<RewardTierDef>(row.Reward.Count);
                foreach (var rewardId in row.Reward)
                    if (rewardDataById.TryGetValue(rewardId, out var tier))
                        tiers.Add(tier);
                tiers.Sort(static (a, b) => a.Threshold.CompareTo(b.Threshold));
                _rewardsBySubRegion[row.ID] = [.. tiers];
            }
        }

        var blockToSubRegions = new Dictionary<ulong, ulong[]>();
        if (tables.TryGet("P_CollectionSubRegionMapping", out _))
        {
            foreach (var row in tables.Rows<P_CollectionSubRegionMapping>())
            {
                var mapped = row.SubRegionList.Where(_validSubRegions.Contains).Distinct().ToArray();
                if (mapped.Length > 0)
                    blockToSubRegions[row.ID] = mapped;
            }
        }

        if (tables.TryGet("P_WorldCollectObjTable", out _))
        {
            foreach (var row in tables.Rows<P_WorldCollectObjTable>())
            {
                var subs = ResolveCollectionSubRegions(row, blockToSubRegions);
                if (subs.Length > 0)
                    _collectObjInfo[row.ID] = (row.TemplateID, subs);
            }
        }

        if (tables.TryGet("C_SewerToGround", out var sewerTable))
        {
            foreach (var row in sewerTable.Rows)
            {
                if (!row.TryGet<ulong>("ID", out var sewerMapId) ||
                    !row.TryGet<ulong>("GroundID", out var groundId) ||
                    !_validSubRegions.Contains(groundId))
                    continue;
                _mapToGroundSubRegion[sewerMapId] = groundId;
                var worldId = sewerMapId / 1_000_000_000UL;
                if (worldId != 0)
                    _sewerWorldToGroundSubRegion.TryAdd(worldId, groundId);
            }
        }

        foreach (var npc in MapService.EnumerateAllFunctionalNpcs(tables))
        {
            RegisterFunctionalNpc(npc.Id, npc.MapId, npc.Type, npc.TemplateId, npc.ExtraInfo);
        }

        ulong ResolveSubRegion(ulong mapId)
        {
            if (_validSubRegions.Contains(mapId)) return mapId;
            if (_mapToGroundSubRegion.TryGetValue(mapId, out var g1) && _validSubRegions.Contains(g1)) return g1;
            if (_sewerWorldToGroundSubRegion.TryGetValue(mapId / 1_000_000_000UL, out var g2) && _validSubRegions.Contains(g2)) return g2;
            return 0;
        }

        void RegisterFunctionalNpc(ulong npcId, ulong mapId, int npcType, ulong tplId, string extraInfo)
        {
            var srId = ResolveSubRegion(mapId);
            if (npcType == 106)
            {
                if (srId != 0)
                {
                    _teleportSubRegion.TryAdd(npcId, srId);
                    if (!_teleportsBySubRegion.TryGetValue(srId, out var list))
                        _teleportsBySubRegion[srId] = list = [];
                    if (!list.Any(x => x.Id == npcId))
                        list.Add((npcId, tplId));
                }
                if (!string.IsNullOrEmpty(extraInfo) && TryParseClusterId(extraInfo, out var clusterId))
                {
                    if (!_clusterToTeleports.TryGetValue(clusterId, out var clusterList))
                        _clusterToTeleports[clusterId] = clusterList = [];
                    if (!clusterList.Contains(npcId))
                        clusterList.Add(npcId);
                }
            }
            else if (npcType == 101 &&
                     tables.TryGet<P_SavePointTemplateTable>(tplId, out var spTpl) &&
                     spTpl.BDefault &&
                     tables.TryGet<P_MapDataTable>(mapId, out var spMap) &&
                     spMap.BClientOnly == 0)
            {
                var spSr = ResolveSubRegion(spMap.ID);
                if (spSr != 0)
                    _defaultSavepointSubRegionByWorld.TryAdd(spMap.WorldID, spSr);
            }
        }

        if (tables.TryGet<P_TasksList_QuestMain>(ChapterOneUnlockStepQuestId, out var q11002))
            _quest11002Steps.AddRange(q11002.Steps);

        if (tables.TryGet("P_ObserveCollectionTable", out _))
        {
            foreach (var row in tables.Rows<P_ObserveCollectionTable>())
            {
                if (!_validSubRegions.Contains(row.SubregionID)) continue;
                if (!_observeToSubRegions.TryGetValue(row.ID, out var list))
                    _observeToSubRegions[row.ID] = list = [];
                if (!list.Contains(row.SubregionID))
                    list.Add(row.SubregionID);
            }
        }
    }

    private sealed record RawSequence(uint Type, uint ParamNum, HashSet<ulong> ParamIds);

    private void LoadProgressSheets(Dictionary<string, Dictionary<ulong, uint[]>> target)
    {
        if (_tables.TryGet("P_RegionProgressTable_Morgue", out _))
            target["P_RegionProgressTable_Morgue"] = _tables.Rows<P_RegionProgressTable_Morgue>()
                .ToDictionary(static r => r.ID, static r => r.SequenceID.ToArray());
        if (_tables.TryGet("P_RegionProgressTable_Four", out _))
            target["P_RegionProgressTable_Four"] = _tables.Rows<P_RegionProgressTable_Four>()
                .ToDictionary(static r => r.ID, static r => r.SequenceID.ToArray());
        if (_tables.TryGet("P_RegionProgressTable_Dayfair", out _))
            target["P_RegionProgressTable_Dayfair"] = _tables.Rows<P_RegionProgressTable_Dayfair>()
                .ToDictionary(static r => r.ID, static r => r.SequenceID.ToArray());
        if (_tables.TryGet("P_RegionProgressTable", out _))
            target["P_RegionProgressTable"] = _tables.Rows<P_RegionProgressTable>()
                .ToDictionary(static r => r.ID, static r => r.SequenceID.ToArray());
    }

    private void LoadSequenceSheets(Dictionary<string, Dictionary<uint, RawSequence>> target)
    {
        if (_tables.TryGet("P_RegionSequenceTable_Morgue", out _))
            target["P_RegionSequenceTable_Morgue"] = _tables.Rows<P_RegionSequenceTable_Morgue>()
                .ToDictionary(static r => r.ID, static r => new RawSequence(r.Type, r.ParamNum, [.. r.ParamID]));
        if (_tables.TryGet("P_RegionSequenceTable_Four", out _))
            target["P_RegionSequenceTable_Four"] = _tables.Rows<P_RegionSequenceTable_Four>()
                .ToDictionary(static r => r.ID, static r => new RawSequence(r.Type, r.ParamNum, [.. r.ParamID]));
        if (_tables.TryGet("P_RegionSequenceTable_Dayfair", out _))
            target["P_RegionSequenceTable_Dayfair"] = _tables.Rows<P_RegionSequenceTable_Dayfair>()
                .ToDictionary(static r => r.ID, static r => new RawSequence(r.Type, r.ParamNum, [.. r.ParamID]));
        if (_tables.TryGet("P_RegionSequenceTable", out _))
            target["P_RegionSequenceTable"] = _tables.Rows<P_RegionSequenceTable>()
                .ToDictionary(static r => r.ID, static r => new RawSequence(
                    r.Type,
                    r.ParamNum.Count > 0 ? r.ParamNum[0] : 0u,
                    [.. r.ParamID.Select(static id => (ulong)id)]));
    }

    private ulong[] ResolveCollectionSubRegions(P_WorldCollectObjTable row,
        Dictionary<ulong, ulong[]> blockToSubRegions)
    {
        var result = new List<ulong>(2);
        if (_validSubRegions.Contains(row.BlockID))
            result.Add(row.BlockID);
        else if (blockToSubRegions.TryGetValue(row.BlockID, out var mapped))
            result.AddRange(mapped);
        if (row.ClientBlockID != 0 && row.ClientBlockID != row.BlockID &&
            _validSubRegions.Contains(row.ClientBlockID) && !result.Contains(row.ClientBlockID))
            result.Add(row.ClientBlockID);
        return [.. result];
    }

    private static bool TryParseClusterId(string extraInfo, out ulong clusterId)
    {
        clusterId = 0;
        const string marker = "ClusterID=";
        var idx = extraInfo.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        var span = extraInfo.AsSpan(idx + marker.Length);
        var len = 0;
        while (len < span.Length && char.IsAsciiDigit(span[len])) len++;
        return len > 0 && ulong.TryParse(span[..len], NumberStyles.None, CultureInfo.InvariantCulture, out clusterId) && clusterId != 0;
    }

    public bool EnsureInitialized(GameplayState state, RoleProfile profile)
    {
        var before = state.UnlockedSubRegions.Count;

        foreach (var spId in state.UnlockedSavepoints)
        {
            if (MapService.SavepointMap(_tables, spId) is { } spMap && _validSubRegions.Contains(spMap.ID))
                state.UnlockedSubRegions.Add(spMap.ID);
        }
        if (state.CurrentSavepoint != 0 &&
            MapService.SavepointMap(_tables, state.CurrentSavepoint) is { } curSpMap &&
            _validSubRegions.Contains(curSpMap.ID))
        {
            state.UnlockedSubRegions.Add(curSpMap.ID);
        }

        foreach (var tpId in state.UnlockedTeleports)
        {
            if (_teleportSubRegion.TryGetValue(tpId, out var sr))
                state.UnlockedSubRegions.Add(sr);
        }

        foreach (var uniqId in state.CollectedWorldObjects.Keys)
        {
            if (uniqId <= uint.MaxValue && _collectObjInfo.TryGetValue((uint)uniqId, out var info))
            {
                foreach (var sr in info.SubRegions)
                    state.UnlockedSubRegions.Add(sr);
            }
        }

        if (state.Quests.Finished.Contains(new(1, 11001)) ||
            profile.WorldMapId == BigWorldContainerMapId ||
            profile.MapId == BigWorldContainerMapId)
        {
            if (_validSubRegions.Contains(MorgueDockSubRegionId))
                state.UnlockedSubRegions.Add(MorgueDockSubRegionId);
        }

        if (HasPassedQuest11002UnlockStep(state) && _validSubRegions.Contains(BigWorldContainerMapId))
            state.UnlockedSubRegions.Add(BigWorldContainerMapId);

        if (profile.MapId != 0 && profile.MapId != BigWorldContainerMapId)
        {
            if (_validSubRegions.Contains(profile.MapId))
                state.UnlockedSubRegions.Add(profile.MapId);
            else if (_mapToGroundSubRegion.TryGetValue(profile.MapId, out var g1))
                state.UnlockedSubRegions.Add(g1);
            else if (_sewerWorldToGroundSubRegion.TryGetValue(profile.MapId / 1_000_000_000UL, out var g2))
                state.UnlockedSubRegions.Add(g2);
        }

        return state.UnlockedSubRegions.Count != before;
    }

    private bool HasPassedQuest11002UnlockStep(GameplayState state)
    {
        if (state.Quests.Finished.Contains(new(1, ChapterOneUnlockStepQuestId)))
            return true;
        var active = state.Quests.Active.Find(static q => q.Key == new QuestKey(1, ChapterOneUnlockStepQuestId));
        if (active == null || _quest11002Steps.Count == 0)
            return false;
        var unlockIdx = _quest11002Steps.IndexOf(ChapterOneUnlockSubRegionStepId);
        var curIdx = _quest11002Steps.IndexOf(active.Step);
        return unlockIdx >= 0 && curIdx > unlockIdx;
    }

    public SubRegionProgress BuildSubRegionProgress(GameplayState state, ulong subRegionId)
    {
        var result = new SubRegionProgress { SubRegionId = subRegionId };
        if (state.ClaimedRegionRewards.TryGetValue(subRegionId, out var claimed) && claimed.Count > 0)
            result.ClaimedProgressValue.Add(claimed.Order());

        if (!_subRegionDefs.TryGetValue(subRegionId, out var def))
        {
            result.SecurityLevel = ResolveSecurityLevel(0);
            return result;
        }

        var teleports = _teleportsBySubRegion.GetValueOrDefault(subRegionId);
        Dictionary<uint, uint>? collectedCountsByTemplate = null;
        ulong completedWeighted = 0;
        ulong totalWeighted = 0;

        foreach (var seq in def.Sequences)
        {
            uint rawCount = 0;
            if (seq.IsTask)
            {
                foreach (var paramId in seq.ParamIds)
                {
                    if (state.Quests.Finished.Contains(new(2, checked((uint)paramId))))
                        rawCount++;
                }
            }
            else if (seq.Type == 3)
            {
                if (teleports != null)
                {
                    foreach (var (tpId, tplId) in teleports)
                    {
                        if (seq.ParamIds.Contains(tplId) && state.UnlockedTeleports.Contains(tpId))
                            rawCount++;
                    }
                }
            }
            else if (seq.Type is 2 or 7)
            {
                collectedCountsByTemplate ??= BuildCollectedCounts(state, subRegionId);
                foreach (var paramId in seq.ParamIds)
                {
                    if (paramId <= uint.MaxValue && collectedCountsByTemplate.TryGetValue((uint)paramId, out var cnt))
                        rawCount += cnt;
                }
            }
            else if (seq.Type == 11)
            {
                foreach (var paramId in seq.ParamIds)
                {
                    if (paramId <= uint.MaxValue && state.ObservedCollections.Contains((uint)paramId))
                        rawCount++;
                }
            }

            var capped = seq.ParamNum > 0 ? Math.Min(rawCount, seq.ParamNum) : rawCount;
            result.Progress.Add(new ProgressData { SequenceId = seq.SequenceId, Count = capped });
            completedWeighted += (ulong)capped * seq.Weight;
            totalWeighted += (ulong)seq.ParamNum * seq.Weight;
        }

        var curProgress = totalWeighted > 0
            ? (uint)Math.Min(10000UL, completedWeighted * 10000UL / totalWeighted)
            : 0u;
        result.CurProgress = curProgress;
        result.SecurityLevel = ResolveSecurityLevel(curProgress);
        return result;
    }

    private Dictionary<uint, uint> BuildCollectedCounts(GameplayState state, ulong subRegionId)
    {
        var counts = new Dictionary<uint, uint>();
        foreach (var uniqId in state.CollectedWorldObjects.Keys)
        {
            if (uniqId > uint.MaxValue || !_collectObjInfo.TryGetValue((uint)uniqId, out var info))
                continue;
            if (!info.SubRegions.Contains(subRegionId))
                continue;
            counts[info.TemplateId] = counts.GetValueOrDefault(info.TemplateId) + 1;
        }
        return counts;
    }

    private uint ResolveSecurityLevel(uint curProgressPermyriad)
    {
        foreach (var (safetyVal, levelId) in _securityLevels)
        {
            if (curProgressPermyriad >= safetyVal * 100u)
                return levelId;
        }
        return 1u;
    }

    private SC_Sub_Region_Update_Ntf BuildUpdateNtf(GameplayState state, ulong subRegionId) => new()
    {
        RegionId = _subRegionToRegion.GetValueOrDefault(subRegionId),
        SubRegionData = BuildSubRegionProgress(state, subRegionId)
    };

    public SC_Res_Region_Progress GetRegionProgress(GameplayContext ctx)
    {
        var rsp = new SC_Res_Region_Progress();
        foreach (var region in _regions)
        {
            var entry = new RegionProgress { RegionId = region.RegionId };
            foreach (var srId in region.SubRegionIds)
            {
                if (ctx.State.UnlockedSubRegions.Contains(srId))
                    entry.SubRegionProgress.Add(BuildSubRegionProgress(ctx.State, srId));
            }
            rsp.RegionProgress.Add(entry);
        }
        return rsp;
    }

    public SC_Res_Claim_Reward ClaimReward(GameplayContext ctx, CS_Req_Claim_Reward req)
    {
        if (!_validSubRegions.Contains(req.SubRegionId) ||
            !ctx.State.UnlockedSubRegions.Contains(req.SubRegionId) ||
            !_rewardsBySubRegion.TryGetValue(req.SubRegionId, out var tiers))
            throw new RuleViolation(EnmTextCode.EnmTextSubRegionNoAvailableRewards);

        var current = BuildSubRegionProgress(ctx.State, req.SubRegionId);
        if (!ctx.State.ClaimedRegionRewards.TryGetValue(req.SubRegionId, out var claimedSet))
            ctx.State.ClaimedRegionRewards[req.SubRegionId] = claimedSet = [];

        var newlyClaimed = new List<uint>();
        var grantedItems = new List<(uint ItemId, uint Count)>();
        foreach (var tier in tiers)
        {
            if (current.CurProgress < tier.Threshold * 100u || !claimedSet.Add(tier.Threshold))
                continue;
            newlyClaimed.Add(tier.Threshold);
            var resolved = tier.DropId != 0 ? _drops.ResolveDrop(tier.DropId) : [];
            if (resolved.Count == 0 && tier.FallbackItems.Length > 0)
                resolved.AddRange(tier.FallbackItems);
            foreach (var (itemId, count) in resolved)
            {
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeRegionProgress);
                grantedItems.Add((itemId, count));
            }
        }

        if (newlyClaimed.Count == 0)
            throw new RuleViolation(EnmTextCode.EnmTextSubRegionNoAvailableRewards);

        DropService.PushAwardShow(ctx, grantedItems, EnmItemReason.EnmItemChangeRegionProgress);
        ctx.NotifyBefore(Cmd.ScSubRegionUpdateNtf, BuildUpdateNtf(ctx.State, req.SubRegionId));
        return new SC_Res_Claim_Reward
        {
            Result = 0,
            SubRegionId = req.SubRegionId,
            ProgressValues = { newlyClaimed }
        };
    }

    public bool TryUnlockSubRegion(GameplayContext ctx, ulong subRegionId)
    {
        if (!_validSubRegions.Contains(subRegionId) || !ctx.State.UnlockedSubRegions.Add(subRegionId))
            return false;
        ctx.Notify(Cmd.ScUnlockSubRegionNtf, new SC_Unlock_Sub_Region_Ntf { SubRegionId = subRegionId });
        ctx.Notify(Cmd.ScSubRegionUpdateNtf, BuildUpdateNtf(ctx.State, subRegionId));
        return true;
    }

    public void NotifySubRegionProgress(GameplayContext ctx, ulong subRegionId)
    {
        if (!_validSubRegions.Contains(subRegionId)) return;
        if (!TryUnlockSubRegion(ctx, subRegionId))
            ctx.Notify(Cmd.ScSubRegionUpdateNtf, BuildUpdateNtf(ctx.State, subRegionId));
    }

    public void OnMapEntered(GameplayContext ctx, MapEntry target)
    {
        if (target.TeleportId != 0 &&
            _teleportSubRegion.TryGetValue(target.TeleportId, out var tpSr) &&
            _validSubRegions.Contains(tpSr))
        {
            TryUnlockSubRegion(ctx, tpSr);
        }
        else if (target.SavepointId != 0 &&
                 MapService.SavepointMap(_tables, target.SavepointId) is { } spMap &&
                 _validSubRegions.Contains(spMap.ID))
        {
            TryUnlockSubRegion(ctx, spMap.ID);
        }
        else if (target.UseWorldSavepoint &&
                 _defaultSavepointSubRegionByWorld.TryGetValue(target.WorldId, out var defSr) &&
                 _validSubRegions.Contains(defSr))
        {
            TryUnlockSubRegion(ctx, defSr);
        }
        else if (target.Id != BigWorldContainerMapId && _validSubRegions.Contains(target.Id))
        {
            TryUnlockSubRegion(ctx, target.Id);
        }
    }

    public void OnSavepointTouched(GameplayContext ctx, ulong savepointId)
    {
        if (MapService.SavepointMap(_tables, savepointId) is { } map && _validSubRegions.Contains(map.ID))
            TryUnlockSubRegion(ctx, map.ID);
    }

    public void OnTeleportUnlocked(GameplayContext ctx, ulong teleportId)
    {
        if (_teleportSubRegion.TryGetValue(teleportId, out var sr) && _validSubRegions.Contains(sr))
            NotifySubRegionProgress(ctx, sr);
    }

    public void OnObserveCompleted(GameplayContext ctx, uint observeCfgId)
    {
        if (!_observeToSubRegions.TryGetValue(observeCfgId, out var subRegions)) return;
        foreach (var sr in subRegions)
            NotifySubRegionProgress(ctx, sr);
    }

    public void OnCollectionOperated(GameplayContext ctx, P_WorldCollectObjTable objRow)
    {
        if (!_collectObjInfo.TryGetValue(objRow.ID, out var info)) return;
        foreach (var sr in info.SubRegions)
        {
            if (TryUnlockSubRegion(ctx, sr)) continue;
            if (_subRegionDefs.TryGetValue(sr, out var def) &&
                def.Sequences.Any(s => s.Type is 2 or 7 && s.ParamIds.Contains(objRow.TemplateID)))
            {
                ctx.Notify(Cmd.ScSubRegionUpdateNtf, BuildUpdateNtf(ctx.State, sr));
            }
        }
    }

    public void OnQuestProgress(GameplayContext ctx, QuestKey key, ulong completedStepId, bool questFinished)
    {
        if (key == new QuestKey(1, ChapterOneUnlockStepQuestId) && completedStepId == ChapterOneUnlockSubRegionStepId)
            TryUnlockSubRegion(ctx, BigWorldContainerMapId);

        if (questFinished && key.Type == 2 && _poiToSubRegions.TryGetValue(key.Id, out var subRegions))
        {
            foreach (var sr in subRegions)
            {
                if (ctx.State.UnlockedSubRegions.Contains(sr))
                    ctx.Notify(Cmd.ScSubRegionUpdateNtf, BuildUpdateNtf(ctx.State, sr));
            }
        }
    }

    public bool OnBattleLeft(GameplayContext ctx, CS_Leave_Battle req)
    {
        var changed = false;
        if (req.BattleEndInfo is { BlockId: > 0 } info && _validSubRegions.Contains(info.BlockId))
        {
            if (TryUnlockSubRegion(ctx, info.BlockId))
                changed = true;
        }
        if (req.BattleResult == EBattleResultType.EnmBattleResultTypeSuccess &&
            req.BattleInstId != 0 &&
            _clusterToTeleports.TryGetValue(req.BattleInstId, out var tpIds))
        {
            var newlyAdded = new List<ulong>();
            foreach (var tpId in tpIds)
            {
                if (ctx.State.UnlockedTeleports.Add(tpId))
                    newlyAdded.Add(tpId);
            }
            if (newlyAdded.Count > 0)
            {
                changed = true;
                ctx.Notify(Cmd.ScUnlockTeleportNtf, new SC_Unlock_Teleport_Ntf { TeleportIdList = { newlyAdded } });
                foreach (var tpId in newlyAdded)
                    OnTeleportUnlocked(ctx, tpId);
            }
        }
        return changed;
    }
}
