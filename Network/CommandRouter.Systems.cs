using System.Globalization;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game;
using SilverPalace.Game.Login;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Http.Services;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterSystems(ITableManager tables, SdkProductCatalog products, LocalPaymentOrderStore? orders)
    {
        // Session-level commands (valid before and after CS_Role_Login)
        Route<CS_Set_Language_Req, SC_Set_Language_Rsp>(Cmd.CsSetLanguageReq, Cmd.ScSetLanguageRsp,
            (_, req, _) =>
            {
                if (req.Language.Length >= (int)EnmSizeLimit.MaxClientLanguageLen)
                    throw new RuleViolation("invalid_language");
                return Task.FromResult(new SC_Set_Language_Rsp { Language = req.Language });
            },
            (r, e) => new() { Result = e, Language = r.Language });
        Route<CS_IdleState_Report_Req, SC_IdleState_Report_Rsp>(Cmd.CsIdleStateReportReq, Cmd.ScIdleStateReportRsp,
            (session, _, _) =>
            {
                if (session.Player != null) session.Touch();
                return Task.FromResult(new SC_IdleState_Report_Rsp());
            },
            (_, _) => new());

        // Map, NPC positions, patrol monsters, teleport, region/collection queries
        Gameplay<CS_Req_Check_Teleport, SC_Res_Check_Teleport>(Cmd.CsReqCheckTeleport, Cmd.ScResCheckTeleport, false,
            (ctx, req) =>
            {
                if (req.TeleportId != 0)
                {
                    var allowed = ctx.State.UnlockedSavepoints.Contains(req.TeleportId) ||
                                  MapService.IsDefaultSavepoint(tables, req.TeleportId) ||
                                  ctx.State.UnlockedTeleports.Contains(req.TeleportId) ||
                                  (MapService.TeleportMap(tables, req.TeleportId, out var isDefaultTp) != null && isDefaultTp);
                    if (!allowed) throw new RuleViolation("locked_teleport");
                }
                return new SC_Res_Check_Teleport { TeleportId = req.TeleportId };
            },
            (r, e) => new() { TeleportId = r.TeleportId, Result = (uint)e });

        Gameplay<CS_Req_Unlock_Teleport, SC_Res_Unlock_Teleport>(Cmd.CsReqUnlockTeleport, Cmd.ScResUnlockTeleport, true,
            (ctx, req) =>
            {
                if (MapService.TeleportMap(tables, req.TeleportId, out _) == null)
                    throw new RuleViolation("locked_teleport");
                if (!ctx.State.UnlockedTeleports.Add(req.TeleportId))
                    throw new RuleViolation(EnmTextCode.EnmTextTeleportAlreadyUnlock);
                _gameplay.Regions.OnTeleportUnlocked(ctx, req.TeleportId);
                return new SC_Res_Unlock_Teleport { TeleportId = req.TeleportId };
            },
            (r, e) => new() { TeleportId = r.TeleportId, Result = (uint)e });

        var npcPositions = new FunctionalNpcPositionCatalog(tables);
        Gameplay<CS_Npc_Pos_Req, SC_Npc_Pos_Res>(Cmd.CsNpcPosReq, Cmd.ScNpcPosRes, false,
            (_, req) => npcPositions.QueryByMaps(req.MapIds),
            (_, e) => new() { Result = e });
        Gameplay<CS_Npc_Pos_By_Id_Req, SC_Npc_Pos_By_Id_Res>(Cmd.CsNpcPosByIdReq, Cmd.ScNpcPosByIdRes, false,
            (_, req) => npcPositions.QueryByIds(req.NpcIds),
            (_, e) => new() { Result = e });

        Gameplay<CS_Patrol_Monster_Req, SC_Patrol_Monster_Res>(Cmd.CsPatrolMonsterReq, Cmd.ScPatrolMonsterRes, false,
            (ctx, _) => _gameplay.PatrolMonsters.GetCooldowns(ctx.State), (_, e) => new() { Result = e });

        Gameplay<CS_Patrol_Monster_Pos_Req, SC_Patrol_Monster_Pos_Res>(
            Cmd.CsPatrolMonsterPosReq, Cmd.ScPatrolMonsterPosRes, false,
            (_, req) => _gameplay.PatrolMonsters.QueryByBlocks(req.BlockList),
            (_, e) => new() { Result = e });

        Gameplay<CS_Expose_Get_Monster_List, SC_Expose_Get_Monster_List>(
            Cmd.CsExposeGetMonsterList, Cmd.ScExposeGetMonsterList, false,
            (_, r) => _gameplay.Expose.GetMonsterList(r.Subregion),
            (r, e) => new() { Result = (uint)e, Subregion = r.Subregion });
        Gameplay<CS_Expose_Get_Line_Data, SC_Expose_Get_Line_Data>(
            Cmd.CsExposeGetLineData, Cmd.ScExposeGetLineData, false,
            (_, _) => _gameplay.Expose.GetLineData(),
            (_, e) => new() { Ret = e });
        Gameplay<CS_Expose_Get_Region_Count, SC_Expose_Get_Region_Count>(
            Cmd.CsExposeGetRegionCount, Cmd.ScExposeGetRegionCount, false,
            (_, _) => _gameplay.Expose.GetRegionCount(),
            (_, e) => new() { Ret = e });
        Gameplay<CS_Collection_Get_List, SC_Collection_Get_List>(
            Cmd.CsCollectionGetList, Cmd.ScCollectionGetList, false,
            (ctx, req) => _gameplay.Collections.GetList(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_Collection_Operate, SC_Collection_Operate>(
            Cmd.CsCollectionOperate, Cmd.ScCollectionOperate, true,
            (ctx, req) => _gameplay.Collections.Operate(ctx, req),
            (r, e) => new() { Result = e, CollectionItem = new OneCollectionData { UniqId = r.UniqId } });
        Gameplay<CS_Map_Get_All_Targets, SC_Map_Get_All_Targets>(
            Cmd.CsMapGetAllTargets, Cmd.ScMapGetAllTargets, false,
            (ctx, _) =>
            {
                var rsp = new SC_Map_Get_All_Targets();
                foreach (var t in ctx.State.MapTrackedTargets)
                    rsp.TrackedTargetList.Add(new TrackedTargetInfo { MapId = t.MapId, TagId = t.TagId, TagType = t.TagType });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Map_Track_Target, SC_Map_Track_Target>(
            Cmd.CsMapTrackTarget, Cmd.ScMapTrackTarget, true,
            (ctx, req) =>
            {
                ctx.State.MapTrackedTargets.RemoveAll(t => t.MapId == req.MapId && t.TagType == req.TagType && t.TagId == req.TagId);
                ctx.State.MapTrackedTargets.Add(new SavedMapTrackTarget { MapId = req.MapId, TagId = req.TagId, TagType = req.TagType });
                return new SC_Map_Track_Target();
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Map_Cancel_Track_Target, SC_Map_Cancel_Track_Target>(
            Cmd.CsMapCancelTrackTarget, Cmd.ScMapCancelTrackTarget, true,
            (ctx, req) =>
            {
                ctx.State.MapTrackedTargets.RemoveAll(t => t.MapId == req.MapId && t.TagType == req.TagType && t.TagId == req.TagId);
                return new SC_Map_Cancel_Track_Target();
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Region_Progress, SC_Res_Region_Progress>(
            Cmd.CsReqRegionProgress, Cmd.ScResRegionProgress, false,
            (ctx, _) => _gameplay.Regions.GetRegionProgress(ctx),
            (_, e) => new() { Result = (uint)e });
        Gameplay<CS_Req_Claim_Reward, SC_Res_Claim_Reward>(
            Cmd.CsReqClaimReward, Cmd.ScResClaimReward, true,
            (ctx, req) => _gameplay.Regions.ClaimReward(ctx, req),
            (r, e) => new() { Result = (uint)e, SubRegionId = r.SubRegionId });
        Gameplay<CS_Req_Unlocked_Wind_Roads, SC_Res_Unlocked_Wind_Roads>(
            Cmd.CsReqUnlockedWindRoads, Cmd.ScResUnlockedWindRoads, false,
            (ctx, _) =>
            {
                var rsp = new SC_Res_Unlocked_Wind_Roads();
                if (ctx.State.UnlockedWindRoads.Count > 0)
                {
                    var entry = new WindRoadData();
                    foreach (var wr in ctx.State.UnlockedWindRoads.Order())
                        entry.WindRoadId.Add(wr);
                    rsp.WindRoads.Add(entry);
                }
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Unlock_Wind_Road_By_Cost, SC_Res_Unlock_Wind_Road_By_Cost>(
            Cmd.CsReqUnlockWindRoadByCost, Cmd.ScResUnlockWindRoadByCost, true,
            (ctx, req) =>
            {
                ctx.State.UnlockedWindRoads.Add((uint)req.WindRoadId);
                return new SC_Res_Unlock_Wind_Road_By_Cost { WindRoadId = req.WindRoadId };
            },
            (r, e) => new() { Result = e, WindRoadId = r.WindRoadId });
        Gameplay<CS_Change_World_Level, SC_Change_World_Level>(
            Cmd.CsChangeWorldLevel, Cmd.ScChangeWorldLevel, true,
            (ctx, req) =>
            {
                if (req.WorldLevel >= 1 && tables.TryGet<P_WorldLevelTable>(req.WorldLevel, out _))
                    ctx.State.WorldLevel = req.WorldLevel;
                return new SC_Change_World_Level { WorldLevel = ctx.State.WorldLevel };
            },
            (r, e) => new() { Result = (uint)e, WorldLevel = r.WorldLevel });

        // Settings
        Gameplay<CS_Req_Setting, SC_Res_Setting>(Cmd.CsReqSetting, Cmd.ScResSetting, false,
            (ctx, _) =>
            {
                var rsp = new SC_Res_Setting { Version = ctx.State.SettingVersion };
                if (ctx.State.SettingModules.Count == 0)
                {
                    for (uint m = 1; m <= 8; m++)
                        rsp.Modules.Add(new ModuleSetting { ModuleType = m, SubVersion = m is 1 or 5 ? 1u : 0u });
                }
                else
                {
                    foreach (var (moduleType, subVersion) in ctx.State.SettingModules.OrderBy(x => x.Key))
                    {
                        var mod = new ModuleSetting { ModuleType = moduleType, SubVersion = subVersion };
                        if (ctx.State.SettingValues.TryGetValue(moduleType, out var values))
                            foreach (var (k, v) in values)
                                mod.Settings.Add(new SettingEntry { Key = k, Value = ByteString.CopyFrom(Convert.FromBase64String(v)) });
                        rsp.Modules.Add(mod);
                    }
                }
                foreach (var (k, entry) in ctx.State.CustomSettings)
                    rsp.CustomSettings.Add(new CustomSettingEntry
                    {
                        Key = k, Value = ByteString.CopyFrom(Convert.FromBase64String(entry.Value)), Version = entry.Version
                    });
                return rsp;
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Req_Set_Setting, SC_Res_Set_Setting>(Cmd.CsReqSetSetting, Cmd.ScResSetSetting, true,
            (ctx, req) =>
            {
                foreach (var change in req.Changes)
                {
                    ctx.State.SettingModules[change.ModuleType] = change.SubVersion;
                    if (!ctx.State.SettingValues.TryGetValue(change.ModuleType, out var values))
                        ctx.State.SettingValues[change.ModuleType] = values = [];
                    foreach (var s in change.Settings)
                        values[s.Key] = s.Value.ToBase64();
                }
                foreach (var custom in req.CustomSettings)
                    ctx.State.CustomSettings[custom.Key] = new SavedCustomSetting(custom.Value.ToBase64(), custom.Version);
                if (req.Version > ctx.State.SettingVersion) ctx.State.SettingVersion = req.Version;
                return new SC_Res_Set_Setting();
            },
            (_, e) => new() { Result = e });

        // Rookie guides & graphic guides
        Gameplay<CS_Rookie_Guide_Infos_Req, SC_Rookie_Guide_Infos_Res>(
            Cmd.CsRookieGuideInfosReq, Cmd.ScRookieGuideInfosRes, false,
            (ctx, _) =>
            {
                var rsp = new SC_Rookie_Guide_Infos_Res();
                foreach (var id in ctx.State.CompletedRookieGuides.Order())
                    rsp.GuideInfos.Add(new Rookie_Guide_Info { GuideId = id, IsGuideComplete = true });
                foreach (var (id, indices) in ctx.State.RookieGuideEvents.OrderBy(x => x.Key))
                    rsp.EventCompleteInfos.Add(new Rookie_Guide_Event_Complete_Info
                    {
                        GuideId = id, IndexCompleted = { indices }
                    });
                return rsp;
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Rookie_Guide_Step_Start_Req, SC_Rookie_Guide_Step_Start_Res>(
            Cmd.CsRookieGuideStepStartReq, Cmd.ScRookieGuideStepStartRes, true,
            (ctx, req) =>
            {
                ctx.State.StartedRookieGuides.Add(req.GuideId);
                return new SC_Rookie_Guide_Step_Start_Res
                {
                    GuideInfo = new Rookie_Guide_Info
                    {
                        GuideId = req.GuideId,
                        StepId = req.StepId,
                        IsGuideComplete = ctx.State.CompletedRookieGuides.Contains(req.GuideId)
                    }
                };
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Rookie_Guide_Step_Complete_Req, SC_Rookie_Guide_Step_Complete_Res>(
            Cmd.CsRookieGuideStepCompleteReq, Cmd.ScRookieGuideStepCompleteRes, true,
            (ctx, req) =>
            {
                ctx.State.CompletedRookieGuides.Add(req.GuideId);
                return new SC_Rookie_Guide_Step_Complete_Res
                {
                    GuideInfo = new Rookie_Guide_Info
                    {
                        GuideId = req.GuideId, StepId = req.StepId, IsGuideComplete = true
                    }
                };
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Rookie_Guide_Event_Modify_Req, SC_Rookie_Guide_Event_Modify_Res>(
            Cmd.CsRookieGuideEventModifyReq, Cmd.ScRookieGuideEventModifyRes, true,
            (ctx, req) =>
            {
                ctx.State.RookieGuideEvents[req.GuideId] = req.IndexCompleted.Distinct().ToList();
                return new SC_Rookie_Guide_Event_Modify_Res
                {
                    EventCompleteInfo = new Rookie_Guide_Event_Complete_Info
                    {
                        GuideId = req.GuideId, IndexCompleted = { ctx.State.RookieGuideEvents[req.GuideId] }
                    }
                };
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Req_Guide_Info, SC_Res_Guide_Info>(Cmd.CsReqGuideInfo, Cmd.ScResGuideInfo, false,
            (ctx, _) =>
            {
                var rsp = new SC_Res_Guide_Info();
                foreach (var id in ctx.State.ReadGuides.Order())
                    rsp.GuideList.Add(new GuideInfo { GuideId = id, State = EnmGuideState.Readed });
                return rsp;
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Req_Read_Guide, SC_Res_Read_Guide>(Cmd.CsReqReadGuide, Cmd.ScResReadGuide, true,
            (ctx, req) =>
            {
                var rsp = new SC_Res_Read_Guide();
                foreach (var id in req.GuideId)
                {
                    ctx.State.ReadGuides.Add(id);
                    rsp.GuideInfo.Add(new GuideInfo { GuideId = id, State = EnmGuideState.Readed });
                }
                return rsp;
            },
            (_, e) => new() { Result = e });

        // Progress events & feature unlocks
        Gameplay<CS_Progress_Event_Trigger, SC_Progress_Event_Trigger>(
            Cmd.CsProgressEventTrigger, Cmd.ScProgressEventTrigger, true,
            (ctx, req) =>
            {
                var key = req.Args.Count > 0 ? $"{req.Event}:{req.Args[0].ToStringUtf8()}" : $"{req.Event}:";
                if (!ctx.State.TriggeredProgressEvents.Add(key))
                    ctx.SessionOnly = true;
                return new() { Event = req.Event, Args = { req.Args } };
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Unlock_Data_Get, SC_Unlock_Data_Get>(Cmd.CsUnlockDataGet, Cmd.ScUnlockDataGet, false,
            (ctx, _) => _gameplay.Unlocks.BuildUnlockData(ctx.State),
            (_, e) => new() { Result = e });

        Gameplay<CS_Unlock_Feature_Play_Animation_Req, SC_Unlock_Feature_Play_Animation_Rsp>(
            Cmd.CsUnlockFeaturePlayAnimationReq, Cmd.ScUnlockFeaturePlayAnimationRsp, true,
            (ctx, req) =>
            {
                ctx.State.PlayedUnlockAnimations.Add(req.FeatureId);
                return new SC_Unlock_Feature_Play_Animation_Rsp();
            },
            (_, e) => new() { Result = e });

        // Interact states
        Gameplay<CS_InteractState_All_Data_REQ, SC_InteractState_All_Data_RSP>(
            Cmd.CsInteractstateAllDataReq, Cmd.ScInteractstateAllDataRsp, false,
            (ctx, _) =>
            {
                var rsp = new SC_InteractState_All_Data_RSP();
                foreach (var (instId, entry) in ctx.State.InteractStates)
                    rsp.InteractStates.Add(new InteractStateData
                    {
                        Type = entry.Type, InstId = instId, State = entry.State
                    });
                return rsp;
            },
            (_, _) => new());

        Gameplay<CS_InteractState_Update_REQ, SC_InteractState_Update_RSP>(
            Cmd.CsInteractstateUpdateReq, Cmd.ScInteractstateUpdateRsp, true,
            (ctx, req) =>
            {
                if (req.InteractState != null)
                {
                    ctx.State.InteractStates[req.InteractState.InstId] =
                        new SavedInteractState(req.InteractState.Type, req.InteractState.State);
                }
                return new SC_InteractState_Update_RSP { InteractState = req.InteractState };
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_InteractState_Del_REQ, SC_InteractState_Del_RSP>(
            Cmd.CsInteractstateDelReq, Cmd.ScInteractstateDelRsp, true,
            (ctx, req) =>
            {
                var removed = ctx.State.InteractStates.Remove(req.InstId);
                return new SC_InteractState_Del_RSP
                {
                    Type = req.Type, InstId = req.InstId, Result = removed ? 0 : 4703
                };
            },
            (r, e) => new() { Type = r.Type, InstId = r.InstId, Result = e });

        // Read-only initializers queried by client on map entry
        Gameplay<CS_Character_Override_List_Req, SC_Character_Override_List_Rsp>(
            Cmd.CsCharacterOverrideListReq, Cmd.ScCharacterOverrideListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_RedPoint_List, SC_RedPoint_List>(
            Cmd.CsReqRedpointList, Cmd.ScResRedpointList, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_RedPoint_MarkRead, SC_RedPoint_MarkRead>(
            Cmd.CsReqRedpointMarkread, Cmd.ScResRedpointMarkread, false,
            (_, req) => new()
            {
                UpdatedStaticReadList = { req.MarkStaticReadList },
                UpdatedDynamicReadList = { req.MarkDynamicReadList }
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Urban_Memory_Read_Book_Request, SC_Urban_Memory_Read_Book_Response>(
            Cmd.CsUrbanMemoryReadBookRequest, Cmd.ScUrbanMemoryReadBookResponse, true,
            (ctx, req) =>
            {
                ctx.State.ReadBooks.Add(req.BookItemId);
                return new SC_Urban_Memory_Read_Book_Response { BookItemId = req.BookItemId };
            },
            (r, e) => new() { Result = e, BookItemId = r.BookItemId });
        Gameplay<CS_Urban_Memory_Submit_Request, SC_Urban_Memory_Submit_Response>(
            Cmd.CsUrbanMemorySubmitRequest, Cmd.ScUrbanMemorySubmitResponse, true,
            (ctx, req) =>
            {
                if (!ctx.State.UrbanMemories.TryGetValue(req.UrbanMemoryId, out var mem))
                    ctx.State.UrbanMemories[req.UrbanMemoryId] = mem = new SavedUrbanMemory { Level = 1 };
                uint addExp = 0;
                foreach (var item in req.SubmitItems)
                {
                    if (item.ItemId == 0 || item.Count == 0) continue;
                    ctx.Change(item.ItemId, -(long)item.Count, (int)EnmItemReason.EnmItemChangeUrbanMemoryObserveReward);
                    addExp += item.Count * 10;
                }
                mem.Exp += addExp;
                if (tables.TryGet("P_UrbanMemoryLevelGroupTable", out _))
                {
                    var lvRows = tables.Rows<P_UrbanMemoryLevelGroupTable>()
                        .Where(r => r.UrbanMemoryID == req.UrbanMemoryId)
                        .ToDictionary(static r => r.UrbanMemoryLevel, static r => r.LevelExp);
                    while (lvRows.TryGetValue(mem.Level + 1, out var need) && need > 0 && mem.Exp >= need)
                    {
                        mem.Exp -= need;
                        mem.Level++;
                    }
                }
                return new SC_Urban_Memory_Submit_Response
                {
                    UrbanMemoryId = req.UrbanMemoryId,
                    SubmittedItems = { req.SubmitItems },
                    NewLevel = mem.Level,
                    NewExperience = mem.Exp
                };
            },
            (r, e) => new() { Result = e, UrbanMemoryId = r.UrbanMemoryId });
        Gameplay<CS_Urban_Memory_Claim_Level_Reward_Request, SC_Urban_Memory_Claim_Level_Reward_Response>(
            Cmd.CsUrbanMemoryClaimLevelRewardRequest, Cmd.ScUrbanMemoryClaimLevelRewardResponse, true,
            (ctx, req) =>
            {
                var rsp = new SC_Urban_Memory_Claim_Level_Reward_Response { UrbanMemoryId = req.UrbanMemoryId };
                var curLv = ctx.State.UrbanMemories.GetValueOrDefault(req.UrbanMemoryId)?.Level ?? 0;
                if (!ctx.State.ClaimedUrbanMemoryLevels.TryGetValue(req.UrbanMemoryId, out var claimed))
                    ctx.State.ClaimedUrbanMemoryLevels[req.UrbanMemoryId] = claimed = [];
                if (tables.TryGet("P_UrbanMemoryLevelGroupTable", out _))
                {
                    foreach (var row in tables.Rows<P_UrbanMemoryLevelGroupTable>()
                                 .Where(r => r.UrbanMemoryID == req.UrbanMemoryId && r.UrbanMemoryLevel <= curLv && claimed.Add(r.UrbanMemoryLevel))
                                 .OrderBy(static r => r.UrbanMemoryLevel))
                    {
                        var rewards = SilverPalace.Game.Systems.ProgressionSystemsService.ParseItemPairs(row.LevelRewardItem);
                        foreach (var (iid, cnt) in rewards)
                            _gameplay.Drops.GrantItem(ctx, iid, cnt, EnmItemReason.EnmItemChangeUrbanMemoryLevelUpReward);
                        SilverPalace.Game.Systems.DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeUrbanMemoryLevelUpReward);
                        rsp.RewardedList.Add(new UrbanMemoryRewardInfo
                        {
                            UrbanMemoryId = req.UrbanMemoryId,
                            Level = row.UrbanMemoryLevel,
                            IsRewarded = true
                        });
                    }
                }
                return rsp;
            },
            (r, e) => new() { Result = e, UrbanMemoryId = r.UrbanMemoryId });
        Gameplay<CS_Urban_Memory_Set_Track_Req, SC_Urban_Memory_Set_Track_Rsp>(
            Cmd.CsUrbanMemorySetTrackReq, Cmd.ScUrbanMemorySetTrackRsp, true,
            (ctx, req) =>
            {
                ctx.State.TrackedCoreCollectionId = req.TrackedCoreCollectionId;
                return new SC_Urban_Memory_Set_Track_Rsp { TrackedCoreCollectionId = req.TrackedCoreCollectionId };
            },
            (r, e) => new() { Result = e, TrackedCoreCollectionId = r.TrackedCoreCollectionId });
        Gameplay<CS_Urban_Memory_Get_Track_Req, SC_Urban_Memory_Get_Track_Rsp>(
            Cmd.CsUrbanMemoryGetTrackReq, Cmd.ScUrbanMemoryGetTrackRsp, false,
            (ctx, _) => new() { TrackedCoreCollectionId = ctx.State.TrackedCoreCollectionId },
            (_, e) => new() { Result = e });
        Gameplay<CS_Compendium_Get_Data, SC_Compendium_Get_Data>(
            Cmd.CsCompendiumGetData, Cmd.ScCompendiumGetData, false,
            (ctx, _) => new() { AwardClaimed = { ctx.State.ClaimedCompendiumAwards.Order() } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Compendium_Award_Claim, SC_Compendium_Award_Claim>(
            Cmd.CsCompendiumAwardClaim, Cmd.ScCompendiumAwardClaim, true,
            (ctx, req) =>
            {
                ctx.State.ClaimedCompendiumAwards.Add(req.AwardId);
                return new SC_Compendium_Award_Claim { AwardId = req.AwardId };
            },
            (r, e) => new() { Result = e, AwardId = r.AwardId });
        Gameplay<CS_Compendium_Award_Claim_All, SC_Compendium_Award_Claim_All>(
            Cmd.CsCompendiumAwardClaimAll, Cmd.ScCompendiumAwardClaimAll, true,
            (ctx, _) => new() { AwardClaimed = { ctx.State.ClaimedCompendiumAwards.Order() } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Charge_Goods_List, SC_Charge_Goods_List>(
            Cmd.CsChargeGoodsList, Cmd.ScChargeGoodsList, false,
            (_, _) =>
            {
                var rsp = new SC_Charge_Goods_List();
                foreach (var product in products.GetAll())
                {
                    rsp.GoodsList.Add(new ChargeGoodsCfg
                    {
                        GoodsId = product.GoodsId,
                        ChargeType = product.ChargeType,
                        SubId = product.SubId,
                        Currency = ByteString.CopyFromUtf8(product.Currency),
                        Price = ByteString.CopyFromUtf8(product.IntegerPriceText)
                    });
                }
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Money_Charge_Goods_List_Req, SC_Money_Charge_Goods_List_Rsp>(
            Cmd.CsMoneyChargeGoodsListReq, Cmd.ScMoneyChargeGoodsListRsp, false,
            (_, _) =>
            {
                var rsp = new SC_Money_Charge_Goods_List_Rsp();
                if (tables.TryGet("P_NewChargeMoneyTable", out _))
                {
                    var chargeBySub = tables.TryGet("P_ChargeTable", out _)
                        ? tables.Rows<P_ChargeTable>()
                            .Where(static r => r.ChargeType == 2)
                            .GroupBy(static r => r.SubID)
                            .ToDictionary(static g => g.Key, static g => g.First().ID)
                        : new Dictionary<uint, uint>();
                    foreach (var row in tables.Rows<P_NewChargeMoneyTable>().OrderBy(static r => r.ID))
                    {
                        rsp.GoodsList.Add(new MoneyChargeGoodsInfo
                        {
                            Id = row.ID,
                            ChargeId = chargeBySub.GetValueOrDefault(row.ID, 0u),
                            ItemId = row.ItemId,
                            BaseNum = row.BaseNum,
                            DoubleBonusNum = row.DoubleBonusNum,
                            BonusNum = row.BonusNum,
                            IsFirstCharge = true
                        });
                    }
                }
                return rsp;
            },
            (_, e) => new() { Result = e });
        Route<CS_Charge_Goods_Order, SC_Charge_Goods_Order>(
            Cmd.CsChargeGoodsOrder, Cmd.ScChargeGoodsOrder,
            async (session, req, _) =>
            {
                var player = session.Player ?? throw new RuleViolation("not_logged_in");
                var currency = req.Currency.IsEmpty ? "CNY" : req.Currency.ToStringUtf8();
                var price = req.Price.IsEmpty ? "0.00" : req.Price.ToStringUtf8();
                var channel = req.Channel.IsEmpty ? "he" : req.Channel.ToStringUtf8();
                if (products.TryGet(req.GoodsId, out var product))
                {
                    currency = product.Currency;
                    price = product.Price;
                }
                var payload = orders is not null
                    ? (await orders.CreateGameOrderAsync(player.Id, req.GoodsId.ToString(CultureInfo.InvariantCulture),
                        currency, price, channel)).GameOrderId
                    : $"G{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
                return new SC_Charge_Goods_Order
                {
                    GoodsId = req.GoodsId,
                    Currency = ByteString.CopyFromUtf8(currency),
                    Price = ByteString.CopyFromUtf8(price),
                    DeveloperPayload = ByteString.CopyFromUtf8(payload),
                    NotifyId = ByteString.CopyFromUtf8("prod_official_cn"),
                    RequestId = req.RequestId
                };
            },
            (r, e) => new() { Result = e, GoodsId = r.GoodsId, RequestId = r.RequestId });
        Gameplay<CS_Charge_Debt_State_Req, SC_Charge_Debt_State_Rsp>(
            Cmd.CsChargeDebtStateReq, Cmd.ScChargeDebtStateRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Store_Goods_Buy_Req, SC_Store_Goods_Buy_Rsp>(
            Cmd.CsStoreGoodsBuyReq, Cmd.ScStoreGoodsBuyRsp, true,
            (ctx, req) =>
            {
                var qty = Math.Max(1u, req.Num);
                TableRow? matched = null;
                foreach (var tname in new[] { "P_StoreTable_Gift", "P_StoreTable_Item" })
                {
                    if (!tables.TryGet(tname, out _)) continue;
                    matched = tables.Rows(tname).FirstOrDefault(r => r.TryGet<uint>("ID", out var id) && id == req.Id);
                    if (matched != null) break;
                }
                if (matched != null)
                {
                    var itemId = matched.TryGet<uint>("Item_Id", out var iid) ? iid : 0u;
                    var itemNum = matched.TryGet<uint>("Item_num", out var inum) ? Math.Max(1u, inum) : 1u;
                    var curParam = matched.TryGet<uint>("Currency_Param", out var cp) ? cp : 0u;
                    var price = matched.TryGet<uint>("Original_Price", out var op) ? op : 0u;
                    if (curParam != 0 && price > 0)
                    {
                        var totalPrice = (long)price * qty;
                        if (ctx.Count(curParam) >= totalPrice)
                            ctx.Change(curParam, -totalPrice, (int)EnmItemReason.EnmItemChangeShopBuy);
                    }
                    if (itemId != 0)
                        _gameplay.Drops.GrantItem(ctx, itemId, (long)itemNum * qty, EnmItemReason.EnmItemChangeShopBuy);
                }
                ctx.State.StoreBoughtCounts[req.Id] = ctx.State.StoreBoughtCounts.GetValueOrDefault(req.Id) + qty;
                ctx.State.TotalShopBuyCount += qty;
                return new SC_Store_Goods_Buy_Rsp { ChargeType = req.ChargeType, Id = req.Id, Num = qty };
            },
            (r, e) => new() { Result = e, ChargeType = r.ChargeType, Id = r.Id, Num = r.Num });
        Gameplay<CS_Big_Month_Card_Buy_Level_Req, SC_Big_Month_Card_Buy_Level_Rsp>(
            Cmd.CsBigMonthCardBuyLevelReq, Cmd.ScBigMonthCardBuyLevelRsp, true,
            (ctx, req) =>
            {
                ctx.State.BigMonthCard.Level += req.BuyLevel;
                return new SC_Big_Month_Card_Buy_Level_Rsp
                {
                    Data = new BigMonthCardData
                    {
                        Grade = (EnmBigMonthCardGrade)ctx.State.BigMonthCard.Grade,
                        Level = ctx.State.BigMonthCard.Level,
                        Exp = ctx.State.BigMonthCard.Exp
                    }
                };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Mini_Item_Exchange_Req, SC_Mini_Item_Exchange_Rsp>(
            Cmd.CsMiniItemExchangeReq, Cmd.ScMiniItemExchangeRsp, true,
            (ctx, req) =>
            {
                if (req.DesItemId != 0 && req.DesItemCount > 0)
                    _gameplay.Drops.GrantItem(ctx, req.DesItemId, req.DesItemCount, EnmItemReason.EnmItemChangeShopBuy);
                return new SC_Mini_Item_Exchange_Rsp
                {
                    SrcItemId = req.SrcItemId,
                    DesItemId = req.DesItemId,
                    DesItemCount = req.DesItemCount
                };
            },
            (r, e) => new() { Result = e, SrcItemId = r.SrcItemId, DesItemId = r.DesItemId });
        Gameplay<CS_Mini_Diamond_Power_Exchange_Req, SC_Mini_Diamond_Power_Exchange_Rsp>(
            Cmd.CsMiniDiamondPowerExchangeReq, Cmd.ScMiniDiamondPowerExchangeRsp, true,
            (ctx, req) =>
            {
                ctx.State.Stamina = (ctx.State.Stamina ?? 240u) + 60u;
                return new SC_Mini_Diamond_Power_Exchange_Rsp { ExchangeId = req.ExchangeId };
            },
            (r, e) => new() { Result = e, ExchangeId = r.ExchangeId });
        Gameplay<CS_Mini_Multi_Item_Exchange_Req, SC_Mini_Multi_Item_Exchange_Rsp>(
            Cmd.CsMiniMultiItemExchangeReq, Cmd.ScMiniMultiItemExchangeRsp, true,
            (ctx, req) =>
            {
                var rsp = new SC_Mini_Multi_Item_Exchange_Rsp { FailIndex = -1 };
                foreach (var e in req.Entries)
                {
                    if (e.DesItemId != 0 && e.DesItemCount > 0)
                        _gameplay.Drops.GrantItem(ctx, e.DesItemId, e.DesItemCount, EnmItemReason.EnmItemChangeShopBuy);
                    rsp.Results.Add(new ItemExchangeEntryResult { DesItemId = e.DesItemId, DesItemCount = e.DesItemCount });
                }
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Monthly_Card_Reward_Claim_Req, SC_Monthly_Card_Reward_Claim_Rsp>(
            Cmd.CsMonthlyCardRewardClaimReq, Cmd.ScMonthlyCardRewardClaimRsp, true,
            (_, _) => new() { RewardState = true },
            (_, e) => new() { Result = e });
        Gameplay<CS_Battle_Pass_Award, SC_Battle_Pass_Award>(
            Cmd.CsBattlePassAward, Cmd.ScBattlePassAward, true,
            (_, req) => new() { Id = req.Id },
            (r, e) => new() { Result = e, Id = r.Id });
        Gameplay<CS_Month_Card_Query, SC_Month_Card_Query>(
            Cmd.CsMonthCardQuery, Cmd.ScMonthCardQuery, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Monthly_Card_Reward_Status_REQ, SC_Monthly_Card_Reward_Status_RSP>(
            Cmd.CsMonthlyCardRewardStatusReq, Cmd.ScMonthlyCardRewardStatusRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Mail_Get_List, SC_Mail_Get_List>(
            Cmd.CsMailGetList, Cmd.ScMailGetList, false,
            (ctx, req) => _gameplay.Mails.GetList(ctx, req),
            (r, _) => new() { FromMailId = r.FromMailId, Count = r.Count });
        Gameplay<CS_Mail_Read, SC_Mail_Read>(
            Cmd.CsMailRead, Cmd.ScMailRead, true,
            (ctx, req) => _gameplay.Mails.Read(ctx, req),
            (r, e) => new() { Result = e, MailId = r.MailId });
        Gameplay<CS_Mail_Recv_Attachments, SC_Mail_Recv_Attachments>(
            Cmd.CsMailRecvAttachments, Cmd.ScMailRecvAttachments, true,
            (ctx, req) => _gameplay.Mails.RecvAttachments(ctx, req),
            (r, e) => new() { Result = e, MailId = r.MailId });
        Gameplay<CS_Mail_Del, SC_Mail_Del>(
            Cmd.CsMailDel, Cmd.ScMailDel, true,
            (ctx, req) => _gameplay.Mails.Delete(ctx, req),
            (r, e) => new() { Result = e, MailId = r.MailId });
        Gameplay<CS_Mail_Del_All_Readed, SC_Mail_Del_All_Readed>(
            Cmd.CsMailDelAllReaded, Cmd.ScMailDelAllReaded, true,
            (ctx, _) => _gameplay.Mails.DeleteAllReaded(ctx),
            (_, e) => new() { Result = e });
        Gameplay<CS_Mail_Recv_All_Attachments, SC_Mail_Recv_All_Attachments>(
            Cmd.CsMailRecvAllAttachments, Cmd.ScMailRecvAllAttachments, true,
            (ctx, _) => _gameplay.Mails.RecvAllAttachments(ctx),
            (_, e) => new() { Result = e });
        Gameplay<CS_Sign_Gift_List_Req, SC_Sign_Gift_List_Rsp>(
            Cmd.CsSignGiftListReq, Cmd.ScSignGiftListRsp, false,
            (ctx, _) => _gameplay.Activities.GetSignGiftList(ctx),
            (_, e) => new() { Result = e });
        Gameplay<CS_Sign_Gift_Claim_Req, SC_Sign_Gift_Claim_Rsp>(
            Cmd.CsSignGiftClaimReq, Cmd.ScSignGiftClaimRsp, true,
            (ctx, req) => _gameplay.Activities.ClaimSignGift(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_Battle_Pass_Data, SC_Battle_Pass_Data>(
            Cmd.CsBattlePassData, Cmd.ScBattlePassData, false,
            (_, req) =>
            {
                var rsp = new SC_Battle_Pass_Data();
                foreach (var id in req.BattlePassId) rsp.Datas.Add(new CmdOneBattelPassData { Id = id });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Limit_Group_Req, SC_Limit_Group_Res>(
            Cmd.CsLimitGroupReq, Cmd.ScLimitGroupRes, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Horse_Track_Info, SC_Res_Horse_Track_Info>(
            Cmd.CsReqHorseTrackInfo, Cmd.ScResHorseTrackInfo, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Activity_List_Req, SC_Activity_List_Res>(
            Cmd.CsActivityListReq, Cmd.ScActivityListRes, false,
            (ctx, _) => _gameplay.Activities.GetActivityList(ctx),
            (_, e) => new() { Result = e });
        Gameplay<CS_Activity_Unlock_Req, SC_Activity_Unlock_Res>(
            Cmd.CsActivityUnlockReq, Cmd.ScActivityUnlockRes, true,
            (ctx, req) => _gameplay.Activities.UnlockActivity(ctx, req),
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_SignIn_Activity_Data, SC_SignIn_Activity_Data>(
            Cmd.CsSigninActivityData, Cmd.ScSigninActivityData, false,
            (ctx, req) => _gameplay.Activities.GetSignInData(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_SignIn_Activity_Reward, SC_SignIn_Activity_Reward>(
            Cmd.CsSigninActivityReward, Cmd.ScSigninActivityReward, true,
            (ctx, req) => _gameplay.Activities.ClaimSignInReward(ctx, req),
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_Task_Activity_Data_Req, SC_Task_Activity_Data_Rsp>(
            Cmd.CsTaskActivityDataReq, Cmd.ScTaskActivityDataRsp, false,
            (ctx, req) => _gameplay.Activities.GetTaskActivityData(ctx, req),
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_Task_Activity_Reward_Req, SC_Task_Activity_Reward_Rsp>(
            Cmd.CsTaskActivityRewardReq, Cmd.ScTaskActivityRewardRsp, true,
            (ctx, req) => _gameplay.Activities.ClaimTaskActivityReward(ctx, req),
            (r, e) => new() { Result = e, ActivityTaskId = r.ActivityTaskId });
        Gameplay<CS_Task_Activity_Claim_All_Req, SC_Task_Activity_Claim_All_Rsp>(
            Cmd.CsTaskActivityClaimAllReq, Cmd.ScTaskActivityClaimAllRsp, true,
            (ctx, req) => _gameplay.Activities.ClaimAllTaskActivityRewards(ctx, req),
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_MultiRewardActivity_Data_Req, SC_MultiRewardActivity_Data_Rsp>(
            Cmd.CsMultiRewardActivityDataReq, Cmd.ScMultiRewardActivityDataRsp, false,
            (_, r) => new() { ActivityId = r.ActivityId },
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_ChallengeStage_Data_Req, SC_ChallengeStage_Data_Rsp>(
            Cmd.CsChallengeStageDataReq, Cmd.ScChallengeStageDataRsp, false,
            (_, req) => _gameplay.Activities.GetChallengeStageData(req),
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_ChallengeStage_Start_Level_Req, SC_ChallengeStage_Start_Level_Rsp>(
            Cmd.CsChallengeStageStartLevelReq, Cmd.ScChallengeStageStartLevelRsp, false,
            (_, req) => new()
            {
                Result = _gameplay.ActivitySchedule.IsActive(req.ActivityId) ? 0 : (int)EnmTextCode.EnmTextParamNotValid,
                ActivityId = req.ActivityId,
                LevelId = req.LevelId
            },
            (r, e) => new() { Result = e, ActivityId = r.ActivityId, LevelId = r.LevelId });
        Gameplay<CS_ChallengeStage_Finish_Level_Req, SC_ChallengeStage_Finish_Level_Rsp>(
            Cmd.CsChallengeStageFinishLevelReq, Cmd.ScChallengeStageFinishLevelRsp, false,
            (_, req) => new() { Result = 0, ActivityId = req.ActivityId, LevelId = req.LevelId },
            (r, e) => new() { Result = e, ActivityId = r.ActivityId, LevelId = r.LevelId });
        Gameplay<CS_ChallengeStage_Reward_Req, SC_ChallengeStage_Reward_Rsp>(
            Cmd.CsChallengeStageRewardReq, Cmd.ScChallengeStageRewardRsp, false,
            (_, req) => new() { Result = 0, ActivityId = req.ActivityId },
            (r, e) => new() { Result = e, ActivityId = r.ActivityId });
        Gameplay<CS_Req_Abyss_Info, SC_Res_Abyss_Info>(
            Cmd.CsReqAbyssInfo, Cmd.ScResAbyssInfo, false,
            (ctx, _) => _gameplay.Activities.GetAbyssInfo(ctx),
            (_, e) => new() { Result = e, AbyssData = new CmdAbyssData() });
        Gameplay<CS_Req_Abyss_Enter, SC_Res_Abyss_Enter>(
            Cmd.CsReqAbyssEnter, Cmd.ScResAbyssEnter, true,
            (ctx, req) => _gameplay.Activities.EnterAbyss(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Abyss_Enter_Already, SC_Res_Abyss_Enter_Already>(
            Cmd.CsReqAbyssEnterAlready, Cmd.ScResAbyssEnterAlready, false,
            (ctx, _) => _gameplay.Activities.EnterAbyssAlready(ctx),
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Abyss_Progress_Update, SC_Res_Abyss_Progress_Update>(
            Cmd.CsReqAbyssProgressUpdate, Cmd.ScResAbyssProgressUpdate, true,
            (ctx, req) => _gameplay.Activities.UpdateAbyssProgress(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Abyss_Finish, SC_Res_Abyss_Finish>(
            Cmd.CsReqAbyssFinish, Cmd.ScResAbyssFinish, true,
            (ctx, req) => _gameplay.Activities.FinishAbyss(ctx, req),
            (r, e) => new() { Result = e, AbyssId = r.AbyssId });
        Gameplay<CS_Req_Abyss_Star_Award, SC_Res_Abyss_Star_Award>(
            Cmd.CsReqAbyssStarAward, Cmd.ScResAbyssStarAward, true,
            (ctx, req) => _gameplay.Activities.ClaimAbyssStarAward(ctx, req),
            (r, e) => new() { Result = e, AbyssId = r.AbyssId });
        Gameplay<CS_Newspaper_All_Req, SC_Newspaper_All_Rsp>(
            Cmd.CsNewspaperAllReq, Cmd.ScNewspaperAllRsp, false,
            (ctx, _) =>
            {
                var rsp = new SC_Newspaper_All_Rsp { PeriodId = 1 };
                if (tables.TryGet("P_Newspaper_Message", out ResourceTable? _))
                    foreach (var r in tables.Rows<P_Newspaper_Message>().Take(20))
                        rsp.AvailableMessageIds.Add(r.ID);
                if (ctx.State.PublishedNewspaperIds.Count > 0)
                    rsp.NewsHistory.Add(new NewspaperIssueArchive { PeriodId = 1, MessageIds = { ctx.State.PublishedNewspaperIds.Order() } });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Newspaper_Publish_Req, SC_Newspaper_Publish_Rsp>(
            Cmd.CsNewspaperPublishReq, Cmd.ScNewspaperPublishRsp, true,
            (ctx, req) =>
            {
                foreach (var mid in req.MessageIds) ctx.State.PublishedNewspaperIds.Add(mid);
                return new SC_Newspaper_Publish_Rsp
                {
                    Issue = new NewspaperIssueArchive
                    {
                        PeriodId = 1,
                        MessageIds = { req.MessageIds },
                        FeedbackConfigIds = { req.FeedbackConfigIds }
                    }
                };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Intel_Risk_Value_Req, SC_Intel_Risk_Value_Rsp>(
            Cmd.CsIntelRiskValueReq, Cmd.ScIntelRiskValueRsp, false,
            (_, _) => new() { RiskValue = 300, RiskCapacity = 300 },
            (_, e) => new() { Result = e });
        Gameplay<CS_Favorite_Gameplay_Full_Req, SC_Favorite_Gameplay_Full_Rsp>(
            Cmd.CsFavoriteGameplayFullReq, Cmd.ScFavoriteGameplayFullRsp, false,
            (ctx, _) => new() { FavoriteIds = { ctx.State.FavoriteGameplayIds } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Favorite_Gameplay_Change_Req, SC_Favorite_Gameplay_Change_Rsp>(
            Cmd.CsFavoriteGameplayChangeReq, Cmd.ScFavoriteGameplayChangeRsp, true,
            (ctx, req) =>
            {
                if (req.IsAdd)
                {
                    if (!ctx.State.FavoriteGameplayIds.Contains(req.EntryId))
                        ctx.State.FavoriteGameplayIds.Add(req.EntryId);
                }
                else
                {
                    ctx.State.FavoriteGameplayIds.Remove(req.EntryId);
                }
                return new SC_Favorite_Gameplay_Change_Rsp { EntryId = req.EntryId, IsAdd = req.IsAdd };
            },
            (r, e) => new() { Result = e, EntryId = r.EntryId, IsAdd = r.IsAdd });
        Gameplay<CS_LockPicking_Data_Req, SC_LockPicking_Data_Rsp>(
            Cmd.CsLockPickingDataReq, Cmd.ScLockPickingDataRsp, false,
            (_, _) => new() { Info = DefaultLockPickingInfo() },
            (_, e) => new() { Result = e });
        Gameplay<CS_LockPicking_Action_Req, SC_LockPicking_Action_Rsp>(
            Cmd.CsLockPickingActionReq, Cmd.ScLockPickingActionRsp, true,
            (ctx, req) =>
            {
                if (req.IsSuccess && req.LockInstanceId != 0)
                    _gameplay.Collections.OnLockPicked(ctx, req.LockInstanceId);
                return new SC_LockPicking_Action_Rsp
                {
                    Result = 0,
                    IsSuccess = req.IsSuccess,
                    Info = DefaultLockPickingInfo()
                };
            },
            (_, e) => new() { Result = e, Info = DefaultLockPickingInfo() });
        Gameplay<CS_Vehicle_Data_Req, SC_Vehicle_Data_Rsp>(
            Cmd.CsVehicleDataReq, Cmd.ScVehicleDataRsp, false,
            (ctx, _) =>
            {
                if (ctx.State.Vehicles.Count == 0)
                    ctx.State.Vehicles[1001] = new SavedVehicle { Uid = 1001, Id = 1001, SkinIds = [201001001] };
                var data = new VehicleData();
                foreach (var v in ctx.State.Vehicles.Values.OrderBy(static x => x.Uid))
                    data.Owned.Add(new OneVehicleData { Uid = v.Uid, Id = v.Id, SkinIds = { v.SkinIds.Order() } });
                return new SC_Vehicle_Data_Rsp
                {
                    Equipped = new VehicleEquipped
                    {
                        Uid = ctx.State.EquippedVehicleUid,
                        Id = ctx.State.EquippedVehicleId,
                        SkinId = ctx.State.EquippedVehicleSkinId
                    },
                    VehicleData = data
                };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Vehicle_Change_Req, SC_Vehicle_Change_Rsp>(
            Cmd.CsVehicleChangeReq, Cmd.ScVehicleChangeRsp, true,
            (ctx, req) =>
            {
                if (req.Uid != 0)
                {
                    ctx.State.EquippedVehicleUid = req.Uid;
                    if (ctx.State.Vehicles.TryGetValue(req.Uid, out var v))
                        ctx.State.EquippedVehicleId = v.Id;
                }
                if (req.SkinId != 0) ctx.State.EquippedVehicleSkinId = req.SkinId;
                return new SC_Vehicle_Change_Rsp { Uid = ctx.State.EquippedVehicleUid, SkinId = ctx.State.EquippedVehicleSkinId };
            },
            (r, e) => new() { Result = e, Uid = r.Uid, SkinId = r.SkinId });
        Gameplay<CS_Vehicle_Horse_Param_Req, SC_Vehicle_Horse_Param_Rsp>(
            Cmd.CsVehicleHorseParamReq, Cmd.ScVehicleHorseParamRsp, false,
            (_, _) => new() { Butler = new ButlerHorseParam() },
            (_, e) => new() { Result = e });
        Gameplay<CS_NpcInteractRecord_Get_Data, SC_NpcInteractRecord_Get_Data>(
            Cmd.CsNpcInteractRecordGetData, Cmd.ScNpcInteractRecordGetData, false,
            (ctx, _) =>
            {
                var rsp = new SC_NpcInteractRecord_Get_Data();
                foreach (var nid in ctx.State.NpcInteractRecords.Order())
                    rsp.Records.Add(new NpcInteractRecordData { NpcId = nid, InteractState = EnmNpcInteractRecordState.Finished });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_NpcInteractRecord_Trigger, SC_NpcInteractRecord_Trigger>(
            Cmd.CsNpcInteractRecordTrigger, Cmd.ScNpcInteractRecordTrigger, true,
            (ctx, req) =>
            {
                if (req.Record != null && req.Record.NpcId != 0)
                    ctx.State.NpcInteractRecords.Add((uint)req.Record.NpcId);
                return new SC_NpcInteractRecord_Trigger { Record = req.Record };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_DisableFunctionList, SC_DisableFunctionList>(
            Cmd.CsDisableFunctionList, Cmd.ScDisableFunctionList, false, (_, _) => new(), (_, e) => new() { Result = e });
    }

    private static LockPickingInfo DefaultLockPickingInfo() => new()
    {
        Level = 1,
        PinInfo = new LockPinInfo
        {
            Quality = 1, Count = 5, Durability = 100, MaxCount = 5, MaxDurability = 100
        }
    };
}
