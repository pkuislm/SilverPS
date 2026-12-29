using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterHouse(HouseService house)
    {
        Gameplay<CS_House_Info_Req, SC_House_Info_Rsp>(
            Cmd.CsHouseInfoReq, Cmd.ScHouseInfoRsp, false,
            (ctx, _) => house.GetHouseInfo(ctx), (_, e) => new() { Result = e, HouseSysInfo = new HouseSysInfo() });
        Gameplay<CS_Buy_House_Req, SC_Buy_House_Rsp>(
            Cmd.CsBuyHouseReq, Cmd.ScBuyHouseRsp, true,
            house.BuyHouse, (_, e) => new() { Result = e });
        Gameplay<CS_Upgrade_House_Req, SC_Upgrade_House_Rsp>(
            Cmd.CsUpgradeHouseReq, Cmd.ScUpgradeHouseRsp, true,
            house.UpgradeHouse, (_, e) => new() { Result = e });
        Gameplay<CS_Claim_House_Income_Req, SC_Claim_House_Income_Rsp>(
            Cmd.CsClaimHouseIncomeReq, Cmd.ScClaimHouseIncomeRsp, true,
            (ctx, _) => house.ClaimHouseIncome(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Dispatch_Character_To_House_Req, SC_Dispatch_Character_To_House_Rsp>(
            Cmd.CsDispatchCharacterToHouseReq, Cmd.ScDispatchCharacterToHouseRsp, true,
            house.DispatchCharacter, (_, e) => new() { Result = e });
        Gameplay<CS_Exit_Character_From_House_Req, SC_Exit_Character_From_House_Rsp>(
            Cmd.CsExitCharacterFromHouseReq, Cmd.ScExitCharacterFromHouseRsp, true,
            house.ExitCharacter, (_, e) => new() { Result = e });
        Gameplay<CS_Claim_Dispatch_Reward_Req, SC_Claim_Dispatch_Reward_Rsp>(
            Cmd.CsClaimDispatchRewardReq, Cmd.ScClaimDispatchRewardRsp, true,
            house.ClaimDispatchReward, (_, e) => new() { Result = e });
        Gameplay<CS_Unlock_House_Req, SC_Unlock_House_Rsp>(
            Cmd.CsUnlockHouseReq, Cmd.ScUnlockHouseRsp, true,
            house.UnlockHouse, (_, e) => new() { Result = e });
        Gameplay<CS_Claim_House_Target_Group_Reward_Req, SC_Claim_House_Target_Group_Reward_Rsp>(
            Cmd.CsClaimHouseTargetGroupRewardReq, Cmd.ScClaimHouseTargetGroupRewardRsp, true,
            (ctx, _) => house.ClaimTargetGroupReward(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Upgrade_House_Sys_Req, SC_Upgrade_House_Sys_Rsp>(
            Cmd.CsUpgradeHouseSysReq, Cmd.ScUpgradeHouseSysRsp, true,
            (ctx, _) => house.UpgradeHouseSys(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_House_Shop_Info_Req, SC_House_Shop_Info_Rsp>(
            Cmd.CsHouseShopInfoReq, Cmd.ScHouseShopInfoRsp, false,
            (ctx, _) => house.GetHouseShopInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Refresh_House_Shop_Goods_Req, SC_Refresh_House_Shop_Goods_Rsp>(
            Cmd.CsRefreshHouseShopGoodsReq, Cmd.ScRefreshHouseShopGoodsRsp, true,
            (ctx, _) => house.RefreshHouseShop(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Buy_House_Shop_Goods_Req, SC_Buy_House_Shop_Goods_Rsp>(
            Cmd.CsBuyHouseShopGoodsReq, Cmd.ScBuyHouseShopGoodsRsp, true,
            house.BuyHouseShopGoods, (_, e) => new() { Result = e });
        Gameplay<CS_Batch_Dispatch_Character_Req, SC_Batch_Dispatch_Character_Rsp>(
            Cmd.CsBatchDispatchCharacterReq, Cmd.ScBatchDispatchCharacterRsp, true,
            house.BatchDispatch, (_, e) => new() { Result = e });
        Gameplay<CS_Batch_Claim_Dispatch_Reward_Req, SC_Batch_Claim_Dispatch_Reward_Rsp>(
            Cmd.CsBatchClaimDispatchRewardReq, Cmd.ScBatchClaimDispatchRewardRsp, true,
            (ctx, _) => house.BatchClaimDispatchReward(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Station_Interior_Resident_Req, SC_Station_Interior_Resident_Rsp>(
            Cmd.CsStationInteriorResidentReq, Cmd.ScStationInteriorResidentRsp, true,
            house.StationInteriorResident, (_, e) => new() { Result = e });
        Gameplay<CS_House_Interior_Char_Interact_Req, SC_House_Interior_Char_Interact_Rsp>(
            Cmd.CsHouseInteriorCharInteractReq, Cmd.ScHouseInteriorCharInteractRsp, true,
            house.InteriorCharInteract, (_, e) => new() { Result = e });
        Gameplay<CS_House_Interior_Data_Req, SC_House_Interior_Data_Rsp>(
            Cmd.CsHouseInteriorDataReq, Cmd.ScHouseInteriorDataRsp, false,
            house.GetInteriorData, (r, e) => new() { Result = e, HouseId = r.HouseId });
        Gameplay<CS_Claim_Intel_Income_Req, SC_Claim_Intel_Income_Rsp>(
            Cmd.CsClaimIntelIncomeReq, Cmd.ScClaimIntelIncomeRsp, true,
            (ctx, _) => house.ClaimIntelIncome(ctx), (_, e) => new() { Result = e });

        // Furniture
        Gameplay<CS_Furniture_Save_House_Placement_Req, SC_Furniture_Save_House_Placement_Rsp>(
            Cmd.CsFurnitureSaveHousePlacementReq, Cmd.ScFurnitureSaveHousePlacementRsp, true,
            house.SaveFurniturePlacement, (_, e) => new() { Result = e });
        Gameplay<CS_Furniture_Get_Inventory_Req, SC_Furniture_Get_Inventory_Rsp>(
            Cmd.CsFurnitureGetInventoryReq, Cmd.ScFurnitureGetInventoryRsp, false,
            (ctx, _) => house.GetFurnitureInventory(ctx), (_, e) => new() { Result = e });

        // Interior Tasks
        Gameplay<CS_House_Interior_Task_Info_Req, SC_House_Interior_Task_Info_Rsp>(
            Cmd.CsHouseInteriorTaskInfoReq, Cmd.ScHouseInteriorTaskInfoRsp, false,
            (ctx, _) => house.GetInteriorTaskInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_House_Interior_Task_Claim_Req, SC_House_Interior_Task_Claim_Rsp>(
            Cmd.CsHouseInteriorTaskClaimReq, Cmd.ScHouseInteriorTaskClaimRsp, true,
            house.ClaimInteriorTask, (_, e) => new() { Result = e });
        Gameplay<CS_House_Interior_Chapter_Claim_Req, SC_House_Interior_Chapter_Claim_Rsp>(
            Cmd.CsHouseInteriorChapterClaimReq, Cmd.ScHouseInteriorChapterClaimRsp, true,
            house.ClaimInteriorChapter, (_, e) => new() { Result = e });

        // Butler
        Gameplay<CS_House_Butler_Info_Req, SC_House_Butler_Info_Rsp>(
            Cmd.CsHouseButlerInfoReq, Cmd.ScHouseButlerInfoRsp, false,
            house.GetButlerInfo, (r, e) => new() { Result = e, HouseId = r.HouseId });
        Gameplay<CS_House_Butler_Upgrade_Skill_Req, SC_House_Butler_Upgrade_Skill_Rsp>(
            Cmd.CsHouseButlerUpgradeSkillReq, Cmd.ScHouseButlerUpgradeSkillRsp, true,
            house.UpgradeButlerSkill, (_, e) => new() { Result = e });
        Gameplay<CS_House_Butler_Claim_Periodic_Req, SC_House_Butler_Claim_Periodic_Rsp>(
            Cmd.CsHouseButlerClaimPeriodicReq, Cmd.ScHouseButlerClaimPeriodicRsp, true,
            house.ClaimButlerPeriodic, (r, e) => new() { Result = e, HouseId = r.HouseId });
        Gameplay<CS_House_Butler_Claim_All_Periodic_Req, SC_House_Butler_Claim_All_Periodic_Rsp>(
            Cmd.CsHouseButlerClaimAllPeriodicReq, Cmd.ScHouseButlerClaimAllPeriodicRsp, true,
            house.ClaimAllButlerPeriodic, (r, e) => new() { Result = e, HouseId = r.HouseId });
    }
}
