using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterProgression(ProgressionSystemsService progression)
    {
        // Urban Memory
        Gameplay<CS_Urban_Memory_Get_Data, SC_Urban_Memory_Get_Data>(
            Cmd.CsUrbanMemoryGetData, Cmd.ScUrbanMemoryGetData, false,
            (ctx, _) => progression.GetUrbanMemoryData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Urban_Memory_Observe_Request, SC_Urban_Memory_Observe_Response>(
            Cmd.CsUrbanMemoryObserveRequest, Cmd.ScUrbanMemoryObserveResponse, true,
            progression.ObserveUrbanMemory, (r, e) => new() { Result = e, ObserveCfgId = r.ObserveCfgId });

        // Newbie Journey
        Gameplay<CS_Newbie_Get_Data_Request, SC_Newbie_Get_Data_Response>(
            Cmd.CsNewbieGetDataRequest, Cmd.ScNewbieGetDataResponse, false,
            (ctx, _) => progression.GetNewbieData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Newbie_Claim_Newbie_Reward_Request, SC_Newbie_Claim_Newbie_Reward_Response>(
            Cmd.CsNewbieClaimNewbieRewardRequest, Cmd.ScNewbieClaimNewbieRewardResponse, true,
            (ctx, req) =>
            {
                var rsp = progression.ClaimNewbieReward(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (r, e) => new() { Result = e, NewbieId = r.NewbieId });
        Gameplay<CS_Newbie_Claim_Stage_Reward_Request, SC_Newbie_Claim_Stage_Reward_Response>(
            Cmd.CsNewbieClaimStageRewardRequest, Cmd.ScNewbieClaimStageRewardResponse, true,
            (ctx, req) =>
            {
                var rsp = progression.ClaimNewbieStageReward(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (r, e) => new() { Result = e, StageId = r.StageId });

        // Repeatable Dungeons & Universal Reward
        Gameplay<CS_Dungeons_Full_Data, SC_Dungeons_Full_Data>(
            Cmd.CsDungeonsFullData, Cmd.ScDungeonsFullData, false,
            (ctx, _) => progression.GetDungeonsFullData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Dungeons_Group_Unlock_Req, SC_Dungeons_Group_Unlock_Rsp>(
            Cmd.CsDungeonsGroupUnlockReq, Cmd.ScDungeonsGroupUnlockRsp, true,
            progression.UnlockDungeonGroup, (r, e) => new() { Result = e, DungeonsGroupId = r.DungeonsGroupId });
        Gameplay<CS_Dungeons_Enter, SC_Dungeons_Enter>(
            Cmd.CsDungeonsEnter, Cmd.ScDungeonsEnter, true,
            progression.EnterDungeon, (r, e) => new() { Result = e, DungeonsId = r.DungeonsId });
        Gameplay<CS_Dungeons_Enter_Already, SC_Dungeons_Enter_Already>(
            Cmd.CsDungeonsEnterAlready, Cmd.ScDungeonsEnterAlready, false,
            (ctx, _) => progression.EnterDungeonAlready(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Dungeons_Current_Data, SC_Dungeons_Current_Data>(
            Cmd.CsDungeonsCurrentData, Cmd.ScDungeonsCurrentData, true,
            progression.UpdateDungeonCurrentData, (_, e) => new() { Result = e });
        Gameplay<CS_Dungeons_Finish, SC_Dungeons_Finish>(
            Cmd.CsDungeonsFinish, Cmd.ScDungeonsFinish, true,
            progression.FinishDungeon, (_, e) => new() { Result = e });
        Gameplay<CS_Dungeons_Replay, SC_Dungeons_Replay>(
            Cmd.CsDungeonsReplay, Cmd.ScDungeonsReplay, true,
            progression.ReplayDungeon, (r, e) => new() { Result = e, DungeonsId = r.DungeonsId });
        Gameplay<CS_Dungeons_Select_Reward_Req, SC_Dungeons_Select_Reward_Rsp>(
            Cmd.CsDungeonsSelectRewardReq, Cmd.ScDungeonsSelectRewardRsp, true,
            progression.SelectDungeonReward, (r, e) => new() { Result = e, DungeonsId = r.DungeonsId, SelectDropId = r.SelectDropId, ContinuousTimes = r.ContinuousTimes });
        Gameplay<CS_Dungeons_Sweep_Req, SC_Dungeons_Sweep_Rsp>(
            Cmd.CsDungeonsSweepReq, Cmd.ScDungeonsSweepRsp, true,
            progression.SweepDungeon, (r, e) => new() { Result = e, DungeonsId = r.DungeonsId });
        Gameplay<CS_Get_Reward, SC_Get_Reward>(
            Cmd.CsGetReward, Cmd.ScGetReward, true,
            (ctx, req) =>
            {
                var rsp = progression.GetReward(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (r, e) => new() { Result = e, Method = r.Method, Id = r.Id });

        // Achievements
        Gameplay<CS_Achievement_Query, SC_Achievement_Query>(
            Cmd.CsAchievementQuery, Cmd.ScAchievementQuery, false,
            (ctx, _) => progression.QueryAchievements(ctx), (_, e) => new() { Result = e, Data = new AchievementData() });
        Gameplay<CS_Achievement_Claim_Reward, SC_Achievement_Claim_Reward>(
            Cmd.CsAchievementClaimReward, Cmd.ScAchievementClaimReward, true,
            (ctx, req) =>
            {
                var rsp = progression.ClaimAchievementReward(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (_, e) => new() { Result = e });

        // Daily Missions
        Gameplay<CS_Daily_Mission_Query, SC_Daily_Mission_Query>(
            Cmd.CsDailyMissionQuery, Cmd.ScDailyMissionQuery, false,
            (ctx, _) => progression.QueryDailyMissions(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Daily_Mission_ActivePoint_Claim, SC_Daily_Mission_ActivePoint_Claim>(
            Cmd.CsDailyMissionActivepointClaim, Cmd.ScDailyMissionActivepointClaim, true,
            (ctx, req) =>
            {
                var rsp = progression.ClaimDailyMissionActivePoint(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Daily_Mission_Reward_Claim, SC_Daily_Mission_Reward_Claim>(
            Cmd.CsDailyMissionRewardClaim, Cmd.ScDailyMissionRewardClaim, true,
            (ctx, _) =>
            {
                var rsp = progression.ClaimDailyMissionReward(ctx);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (_, e) => new() { Result = e });

        // Character Affinity
        Gameplay<CS_Req_Affinity_Info, SC_Res_Affinity_Info>(
            Cmd.CsReqAffinityInfo, Cmd.ScResAffinityInfo, false,
            (ctx, _) => progression.GetAffinityInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Assistant, SC_Res_Affinity_Assistant>(
            Cmd.CsReqAffinityAssistant, Cmd.ScResAffinityAssistant, true,
            progression.SetAffinityAssistant, (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Gift, SC_Res_Affinity_Gift>(
            Cmd.CsReqAffinityGift, Cmd.ScResAffinityGift, true,
            (ctx, req) =>
            {
                var rsp = progression.SendAffinityGift(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Reward, SC_Res_Affinity_Reward>(
            Cmd.CsReqAffinityReward, Cmd.ScResAffinityReward, true,
            progression.ClaimAffinityReward, (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Event, SC_Res_Affinity_Event>(
            Cmd.CsReqAffinityEvent, Cmd.ScResAffinityEvent, true,
            progression.TriggerAffinityEvent, (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Couple_Action, SC_Res_Affinity_Couple_Action>(
            Cmd.CsReqAffinityCoupleAction, Cmd.ScResAffinityCoupleAction, true,
            progression.AffinityCoupleAction, (r, e) => new() { Result = e, CharUid = r.CharUid, CoupleActionId = r.CoupleActionId });
        Gameplay<CS_Req_Affinity_Read_Stage, SC_Res_Affinity_Read_Stage>(
            Cmd.CsReqAffinityReadStage, Cmd.ScResAffinityReadStage, true,
            progression.AffinityReadStage, (r, e) => new() { Result = e, CharUid = r.CharUid, ReadStage = r.ReadStage });
        Gameplay<CS_Req_Affinity_Read_Intel, SC_Res_Affinity_Read_Intel>(
            Cmd.CsReqAffinityReadIntel, Cmd.ScResAffinityReadIntel, true,
            progression.AffinityReadIntel, (r, e) => new() { Result = e, CharUid = r.CharUid });
        Gameplay<CS_Req_Affinity_Memoir_Event_List, SC_Res_Affinity_Memoir_Event_List>(
            Cmd.CsReqAffinityMemoirEventList, Cmd.ScResAffinityMemoirEventList, false,
            (ctx, _) => progression.GetAffinityMemoirEvents(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Rollback_Task, SC_Res_Affinity_Rollback_Task>(
            Cmd.CsReqAffinityRollbackTask, Cmd.ScResAffinityRollbackTask, true,
            (ctx, _) => _gameplay.Quests.RollbackAffinityTasks(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Affinity_Invite_Start, SC_Res_Affinity_Invite_Start>(
            Cmd.CsReqAffinityInviteStart, Cmd.ScResAffinityInviteStart, true,
            progression.StartAffinityInvite, (r, e) => new() { Result = e, CharUid = r.CharUid, LocationId = r.LocationId });
        Gameplay<CS_Req_Affinity_Accept_Date_Task, SC_Res_Affinity_Accept_Date_Task>(
            Cmd.CsReqAffinityAcceptDateTask, Cmd.ScResAffinityAcceptDateTask, true,
            (ctx, req) =>
            {
                var rsp = progression.AcceptAffinityDateTask(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (r, e) => new() { Result = e, Id = r.Id });
        Gameplay<CS_Req_Affinity_Read_Voice, SC_Res_Affinity_Read_Voice>(
            Cmd.CsReqAffinityReadVoice, Cmd.ScResAffinityReadVoice, true,
            progression.AffinityReadVoice, (r, e) => new() { Result = e, CharUid = r.CharUid });
        Gameplay<CS_Req_Affinity_Read_Memoir_Photo, SC_Res_Affinity_Read_Memoir_Photo>(
            Cmd.CsReqAffinityReadMemoirPhoto, Cmd.ScResAffinityReadMemoirPhoto, true,
            progression.AffinityReadMemoirPhoto, (r, e) => new() { Result = e, CharUid = r.CharUid });
        Gameplay<CS_Req_Affinity_Set_Cover_Photo, SC_Res_Affinity_Set_Cover_Photo>(
            Cmd.CsReqAffinitySetCoverPhoto, Cmd.ScResAffinitySetCoverPhoto, true,
            progression.AffinitySetCoverPhoto, (r, e) => new() { Result = e, CharUid = r.CharUid, MemoirPhotoId = r.MemoirPhotoId });
        Gameplay<CS_Req_Affinity_Read_Memoir_Event, SC_Res_Affinity_Read_Memoir_Event>(
            Cmd.CsReqAffinityReadMemoirEvent, Cmd.ScResAffinityReadMemoirEvent, true,
            progression.AffinityReadMemoirEvent, (r, e) => new() { Result = e, CharUid = r.CharUid });
        Gameplay<CS_Req_Affinity_Memoir_Favorite, SC_Res_Affinity_Memoir_Favorite>(
            Cmd.CsReqAffinityMemoirFavorite, Cmd.ScResAffinityMemoirFavorite, true,
            progression.AffinityMemoirFavorite, (r, e) => new() { Result = e, CharUid = r.CharUid, Id = r.Id, IsFavorite = r.IsFavorite });

        // Letters
        Gameplay<CS_Letter_All_Req, SC_Letter_All_Rsp>(
            Cmd.CsLetterAllReq, Cmd.ScLetterAllRsp, false,
            (ctx, _) => progression.GetLetters(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Letter_Read_Req, SC_Letter_Read_Rsp>(
            Cmd.CsLetterReadReq, Cmd.ScLetterReadRsp, true,
            progression.ReadLetter, (r, e) => new() { Result = e, LetterId = r.LetterId });
        Gameplay<CS_Letter_Reply_Req, SC_Letter_Reply_Rsp>(
            Cmd.CsLetterReplyReq, Cmd.ScLetterReplyRsp, true,
            (ctx, req) =>
            {
                var rsp = progression.ReplyLetter(ctx, req);
                _gameplay.Quests.NotifyExternalEvent(ctx);
                return rsp;
            },
            (r, e) => new() { Result = e, LetterId = r.LetterId });
        Gameplay<CS_Letter_Get_Reward_Req, SC_Letter_Get_Reward_Rsp>(
            Cmd.CsLetterGetRewardReq, Cmd.ScLetterGetRewardRsp, true,
            progression.ClaimLetterReward, (r, e) => new() { Result = e, LetterId = r.LetterId });
        Gameplay<CS_Letter_Mark_Page_Opened_Req, SC_Letter_Mark_Page_Opened_Rsp>(
            Cmd.CsLetterMarkPageOpenedReq, Cmd.ScLetterMarkPageOpenedRsp, true,
            (ctx, _) => progression.MarkLetterPageOpened(ctx), (_, e) => new() { Result = e });

        // Intel Center
        Gameplay<CS_Intel_Center_Info_Req, SC_Intel_Center_Info_Rsp>(
            Cmd.CsIntelCenterInfoReq, Cmd.ScIntelCenterInfoRsp, false,
            (ctx, _) => progression.GetIntelCenterInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Intel_Upgrade_Req, SC_Intel_Upgrade_Rsp>(
            Cmd.CsIntelUpgradeReq, Cmd.ScIntelUpgradeRsp, true,
            (ctx, _) => progression.UpgradeIntelCenter(ctx), (_, e) => new() { Result = e });

        // World Skill Tree
        Gameplay<CS_WorldSkillTree_Data_Req, SC_WorldSkillTree_Data_Rsp>(
            Cmd.CsWorldSkillTreeDataReq, Cmd.ScWorldSkillTreeDataRsp, false,
            (ctx, _) => progression.GetWorldSkillTreeData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_WorldSkillTree_Upgrade_Node_Req, SC_WorldSkillTree_Upgrade_Node_Rsp>(
            Cmd.CsWorldSkillTreeUpgradeNodeReq, Cmd.ScWorldSkillTreeUpgradeNodeRsp, true,
            progression.UpgradeWorldSkillTreeNode, (_, e) => new() { Result = e });

        // Store
        Gameplay<CS_Store_Goods_List_Req, SC_Store_Goods_List_Rsp>(
            Cmd.CsStoreGoodsListReq, Cmd.ScStoreGoodsListRsp, false,
            progression.GetStoreGoodsList, (r, e) => new() { Result = e, ChargeType = r.ChargeType });

        // Big Month Card
        Gameplay<CS_Big_Month_Card_Period_Req, SC_Big_Month_Card_Period_Rsp>(
            Cmd.CsBigMonthCardPeriodReq, Cmd.ScBigMonthCardPeriodRsp, false,
            (_, _) => progression.GetBigMonthCardPeriod(), (_, e) => new() { Result = e, Period = new BigMonthCardPeriodInfo() });
        Gameplay<CS_Big_Month_Card_Data_Req, SC_Big_Month_Card_Data_Rsp>(
            Cmd.CsBigMonthCardDataReq, Cmd.ScBigMonthCardDataRsp, false,
            (ctx, _) => progression.GetBigMonthCardData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Big_Month_Card_Claim_Award_Req, SC_Big_Month_Card_Claim_Award_Rsp>(
            Cmd.CsBigMonthCardClaimAwardReq, Cmd.ScBigMonthCardClaimAwardRsp, true,
            progression.ClaimBigMonthCardAward, (_, e) => new() { Result = e });
        Gameplay<CS_Big_Month_Card_Claim_Event_Exp_Req, SC_Big_Month_Card_Claim_Event_Exp_Rsp>(
            Cmd.CsBigMonthCardClaimEventExpReq, Cmd.ScBigMonthCardClaimEventExpRsp, true,
            progression.ClaimBigMonthCardEventExp, (_, e) => new() { Result = e });

        // Blindbox Activity
        Gameplay<CS_BlindboxActivity_Data_Req, SC_BlindboxActivity_Data_Rsp>(
            Cmd.CsBlindboxActivityDataReq, Cmd.ScBlindboxActivityDataRsp, false,
            progression.GetBlindboxData, (r, e) => new() { Result = e, Info = new BlindboxActivityInfo { ActivityId = r.ActivityId } });
        Gameplay<CS_Blindbox_Draw_Req, SC_Blindbox_Draw_Rsp>(
            Cmd.CsBlindboxDrawReq, Cmd.ScBlindboxDrawRsp, true,
            progression.DrawBlindbox, (_, e) => new() { Result = e });
    }
}
