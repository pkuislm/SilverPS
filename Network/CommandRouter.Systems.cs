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

        Gameplay<CS_Npc_Pos_Req, SC_Npc_Pos_Res>(Cmd.CsNpcPosReq, Cmd.ScNpcPosRes, false,
            (_, req) =>
            {
                var rsp = new SC_Npc_Pos_Res();
                if (req.MapIds.Count == 0) return rsp;
                var wanted = req.MapIds.Take(2000).ToHashSet();
                foreach (var npc in tables.Rows<P_FunctionalNPCTable>())
                {
                    if (!wanted.Contains(npc.MapID)) continue;
                    rsp.Npcs.Add(new NpcPos
                    {
                        Id = npc.ID,
                        Pos = ParseScaledVector(npc.Position?.Items),
                        Rot = ParseScaledRotator(npc.Rotation?.Items)
                    });
                }
                return rsp;
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Patrol_Monster_Req, SC_Patrol_Monster_Res>(Cmd.CsPatrolMonsterReq, Cmd.ScPatrolMonsterRes, false,
            (_, _) => new(), (_, e) => new() { Result = e });

        Gameplay<CS_Patrol_Monster_Pos_Req, SC_Patrol_Monster_Pos_Res>(
            Cmd.CsPatrolMonsterPosReq, Cmd.ScPatrolMonsterPosRes, false,
            (_, req) =>
            {
                var rsp = new SC_Patrol_Monster_Pos_Res();
                if (req.BlockList.Count == 0) return rsp;
                var wanted = req.BlockList.ToHashSet();
                foreach (var monster in tables.Rows<P_PatrolMonsterClusterTable>())
                {
                    if (!wanted.Contains(monster.BlockID)) continue;
                    rsp.Monsters.Add(new MonsterPos
                    {
                        Id = monster.ID,
                        Pos = ParseScaledVector(monster.Position?.Items),
                        Rot = ParseScaledRotator(monster.Rotation?.Items)
                    });
                }
                return rsp;
            },
            (_, e) => new() { Result = e });

        Gameplay<CS_Expose_Get_Monster_List, SC_Expose_Get_Monster_List>(
            Cmd.CsExposeGetMonsterList, Cmd.ScExposeGetMonsterList, false,
            (_, r) => new() { Subregion = r.Subregion },
            (r, e) => new() { Result = (uint)e, Subregion = r.Subregion });
        Gameplay<CS_Expose_Get_Line_Data, SC_Expose_Get_Line_Data>(
            Cmd.CsExposeGetLineData, Cmd.ScExposeGetLineData, false, (_, _) => new(), (_, e) => new() { Ret = e });
        Gameplay<CS_Expose_Get_Region_Count, SC_Expose_Get_Region_Count>(
            Cmd.CsExposeGetRegionCount, Cmd.ScExposeGetRegionCount, false, (_, _) => new(), (_, e) => new() { Ret = e });
        Gameplay<CS_Collection_Get_List, SC_Collection_Get_List>(
            Cmd.CsCollectionGetList, Cmd.ScCollectionGetList, false,
            (ctx, req) => _gameplay.Collections.GetList(ctx, req),
            (_, e) => new() { Result = e });
        Gameplay<CS_Collection_Operate, SC_Collection_Operate>(
            Cmd.CsCollectionOperate, Cmd.ScCollectionOperate, true,
            (ctx, req) => _gameplay.Collections.Operate(ctx, req),
            (r, e) => new() { Result = e, CollectionItem = new OneCollectionData { UniqId = r.UniqId } });
        Gameplay<CS_Map_Get_All_Targets, SC_Map_Get_All_Targets>(
            Cmd.CsMapGetAllTargets, Cmd.ScMapGetAllTargets, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Region_Progress, SC_Res_Region_Progress>(
            Cmd.CsReqRegionProgress, Cmd.ScResRegionProgress, false,
            (ctx, _) => _gameplay.Regions.GetRegionProgress(ctx),
            (_, e) => new() { Result = (uint)e });
        Gameplay<CS_Req_Claim_Reward, SC_Res_Claim_Reward>(
            Cmd.CsReqClaimReward, Cmd.ScResClaimReward, true,
            (ctx, req) => _gameplay.Regions.ClaimReward(ctx, req),
            (r, e) => new() { Result = (uint)e, SubRegionId = r.SubRegionId });
        Gameplay<CS_Req_Unlocked_Wind_Roads, SC_Res_Unlocked_Wind_Roads>(
            Cmd.CsReqUnlockedWindRoads, Cmd.ScResUnlockedWindRoads, false, (_, _) => new(), (_, e) => new() { Result = e });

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
        Gameplay<CS_Urban_Memory_Get_Track_Req, SC_Urban_Memory_Get_Track_Rsp>(
            Cmd.CsUrbanMemoryGetTrackReq, Cmd.ScUrbanMemoryGetTrackRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Compendium_Get_Data, SC_Compendium_Get_Data>(
            Cmd.CsCompendiumGetData, Cmd.ScCompendiumGetData, false, (_, _) => new(), (_, e) => new() { Result = e });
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
        Gameplay<CS_House_Info_Req, SC_House_Info_Rsp>(
            Cmd.CsHouseInfoReq, Cmd.ScHouseInfoRsp, false,
            (_, _) => new() { HouseSysInfo = new HouseSysInfo() },
            (_, e) => new() { Result = e, HouseSysInfo = new HouseSysInfo() });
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
        Gameplay<CS_Compose_Get_Recipes, SC_Compose_Get_Recipes>(
            Cmd.CsComposeGetRecipes, Cmd.ScComposeGetRecipes, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Equipment_Data, SC_Equipment_Data>(
            Cmd.CsEquipmentData, Cmd.ScEquipmentData, false,
            (_, req) => new() { PageCur = Math.Max(1u, req.Page), PageMax = 1 },
            (_, e) => new() { Result = e });
        Gameplay<CS_Text_Mask_Query_Req, SC_Text_Mask_Query_Rsp>(
            Cmd.CsTextMaskQueryReq, Cmd.ScTextMaskQueryRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Newspaper_All_Req, SC_Newspaper_All_Rsp>(
            Cmd.CsNewspaperAllReq, Cmd.ScNewspaperAllRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Follow_Reward_Req, SC_Follow_Reward_Rsp>(
            Cmd.CsFollowRewardReq, Cmd.ScFollowRewardRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Talent_Req, SC_Wanted_Talent_Rsp>(
            Cmd.CsWantedTalentReq, Cmd.ScWantedTalentRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gem_Chain_Req, SC_Wanted_Gem_Chain_Rsp>(
            Cmd.CsWantedGemChainReq, Cmd.ScWantedGemChainRsp, false,
            (_, _) => new() { GemChain = new CmdWantedGemChain() },
            (_, e) => new() { Result = e });
        Gameplay<CS_Hunt_Book_Query_Req, SC_Hunt_Book_Query_Rsp>(
            Cmd.CsHuntBookQueryReq, Cmd.ScHuntBookQueryRsp, false,
            (_, _) => new() { Book = new HuntBook() },
            (_, e) => new() { Result = e });
        Gameplay<CS_Intel_Risk_Value_Req, SC_Intel_Risk_Value_Rsp>(
            Cmd.CsIntelRiskValueReq, Cmd.ScIntelRiskValueRsp, false,
            (_, _) => new() { RiskValue = 300, RiskCapacity = 300 },
            (_, e) => new() { Result = e });
        Gameplay<CS_Favorite_Gameplay_Full_Req, SC_Favorite_Gameplay_Full_Rsp>(
            Cmd.CsFavoriteGameplayFullReq, Cmd.ScFavoriteGameplayFullRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Profile_Full_Data_Req, SC_Profile_Full_Data_Rsp>(
            Cmd.CsProfileFullDataReq, Cmd.ScProfileFullDataRsp, false,
            (ctx, _) =>
            {
                var icons = ctx.State.Characters.UnlockedHeadIcons.Order().ToArray();
                var defaultIcon = _gameplay.Characters.DefaultHeadIconForGender(ctx.Player.Profile.Gender);
                var headIconId = icons.Contains(defaultIcon) ? defaultIcon : (icons.Length > 0 ? icons[0] : defaultIcon);
                var rsp = new SC_Profile_Full_Data_Rsp
                {
                    ProfileData = new ProfileData
                    {
                        Uid = (ulong)ctx.Player.Id,
                        Name = ByteString.CopyFromUtf8(ctx.Player.Profile.Name),
                        NameCode = GameHandlers.NameCodeFor(ctx.Player.Profile),
                        Level = checked((int)ctx.State.TeamLevel),
                        WorldLevel = checked((int)ctx.State.WorldLevel),
                        HeadIconId = headIconId,
                        HeadFrameId = 22220001,
                        Gender = (EnmGender)ctx.Player.Profile.Gender,
                        CharacterUnlockCount = ctx.State.Characters.Owned.Count,
                        MotiveUnlockCount = ctx.State.Motives.Owned.Count
                    }
                };
                rsp.UnlockedHeadIconList.Add(icons);
                return rsp;
            },
            (_, e) => new() { Result = e });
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
        Gameplay<CS_Chat_Get_Conv_List, SC_Chat_Get_Conv_List>(
            Cmd.CsChatGetConvList, Cmd.ScChatGetConvList, false, (_, _) => new(), (_, _) => new());
        Gameplay<CS_Friend_Setting_List_Req, SC_Friend_Setting_List_Rsp>(
            Cmd.CsFriendSettingListReq, Cmd.ScFriendSettingListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Furniture_Get_Inventory_Req, SC_Furniture_Get_Inventory_Rsp>(
            Cmd.CsFurnitureGetInventoryReq, Cmd.ScFurnitureGetInventoryRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Vehicle_Data_Req, SC_Vehicle_Data_Rsp>(
            Cmd.CsVehicleDataReq, Cmd.ScVehicleDataRsp, false,
            (_, _) => new() { Equipped = new VehicleEquipped(), VehicleData = new VehicleData() },
            (_, e) => new() { Result = e });
        Gameplay<CS_Vehicle_Horse_Param_Req, SC_Vehicle_Horse_Param_Rsp>(
            Cmd.CsVehicleHorseParamReq, Cmd.ScVehicleHorseParamRsp, false,
            (_, _) => new() { Butler = new ButlerHorseParam() },
            (_, e) => new() { Result = e });
        Gameplay<CS_NpcInteractRecord_Get_Data, SC_NpcInteractRecord_Get_Data>(
            Cmd.CsNpcInteractRecordGetData, Cmd.ScNpcInteractRecordGetData, false, (_, _) => new(), (_, e) => new() { Result = e });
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

    private static Vector3Int ParseScaledVector(Google.Protobuf.Collections.RepeatedField<ByteString>? items)
    {
        if (items == null || items.Count < 4) return new Vector3Int();
        return new Vector3Int
        {
            X = ParseScaledCoord(items[1]),
            Y = ParseScaledCoord(items[2]),
            Z = ParseScaledCoord(items[3])
        };
    }

    private static Vector3Int ParseScaledRotator(Google.Protobuf.Collections.RepeatedField<ByteString>? items)
    {
        if (items == null || items.Count < 4) return new Vector3Int();
        return new Vector3Int
        {
            X = ParseScaledCoord(items[1]),
            Y = ParseScaledCoord(items[2]),
            Z = ParseScaledCoord(items[3])
        };
    }

    private static int ParseScaledCoord(ByteString value) =>
        double.TryParse(value.ToStringUtf8(), NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            ? checked((int)Math.Round(num * 100.0))
            : 0;
}
