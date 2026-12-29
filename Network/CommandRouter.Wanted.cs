using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterWanted(WantedService wanted)
    {
        Gameplay<CS_Wanted_Talent_Req, SC_Wanted_Talent_Rsp>(
            Cmd.CsWantedTalentReq, Cmd.ScWantedTalentRsp, false,
            (ctx, _) => wanted.GetTalents(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Talent_Active_Req, SC_Wanted_Talent_Active_Rsp>(
            Cmd.CsWantedTalentActiveReq, Cmd.ScWantedTalentActiveRsp, true,
            wanted.ActivateTalent, (r, e) => new() { Result = e, NodeId = r.NodeId });
        Gameplay<CS_Wanted_Talent_Reset_Req, SC_Wanted_Talent_Reset_Rsp>(
            Cmd.CsWantedTalentResetReq, Cmd.ScWantedTalentResetRsp, true,
            wanted.ResetTalent, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gem_Chain_Req, SC_Wanted_Gem_Chain_Rsp>(
            Cmd.CsWantedGemChainReq, Cmd.ScWantedGemChainRsp, false,
            (_, _) => wanted.GetGemChain(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gems_Req, SC_Wanted_Gems_Rsp>(
            Cmd.CsWantedGemsReq, Cmd.ScWantedGemsRsp, false,
            (ctx, _) => wanted.GetGems(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gem_Evolve_Req, SC_Wanted_Gem_Evolve_Rsp>(
            Cmd.CsWantedGemEvolveReq, Cmd.ScWantedGemEvolveRsp, true,
            wanted.EvolveGem, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gem_Merge_Req, SC_Wanted_Gem_Merge_Rsp>(
            Cmd.CsWantedGemMergeReq, Cmd.ScWantedGemMergeRsp, true,
            wanted.MergeGem, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Gem_Auto_Equip_Req, SC_Wanted_Gem_Auto_Equip_Rsp>(
            Cmd.CsWantedGemAutoEquipReq, Cmd.ScWantedGemAutoEquipRsp, true,
            (_, r) => new() { Off = r.Off }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Bionics_Attrib_Query, SC_Wanted_Bionics_Attrib_Query>(
            Cmd.CsWantedBionicsAttribQuery, Cmd.ScWantedBionicsAttribQuery, false,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Outside_Data, SC_Wanted_Outside_Data>(
            Cmd.CsWantedOutsideData, Cmd.ScWantedOutsideData, false,
            (ctx, _) => wanted.GetOutsideData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Enter_Wanted, SC_Enter_Wanted>(
            Cmd.CsEnterWanted, Cmd.ScEnterWanted, true,
            wanted.EnterWanted, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Inside_Data, SC_Wanted_Inside_Data>(
            Cmd.CsWantedInsideData, Cmd.ScWantedInsideData, false,
            wanted.GetInsideData, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Choose_Award, SC_Wanted_Choose_Award>(
            Cmd.CsWantedChooseAward, Cmd.ScWantedChooseAward, true,
            wanted.ChooseAward, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Over, SC_Wanted_Over>(
            Cmd.CsWantedOver, Cmd.ScWantedOver, true,
            wanted.OverWanted, (r, e) => new() { Result = e, WantedId = r.WantedId });
        Gameplay<CS_Wanted_Stamina_Exchange, SC_Wanted_Stamina_Exchange>(
            Cmd.CsWantedStaminaExchange, Cmd.ScWantedStaminaExchange, true,
            (_, r) => new() { Times = r.Times }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Reset_Point, SC_Wanted_Reset_Point>(
            Cmd.CsWantedResetPoint, Cmd.ScWantedResetPoint, true,
            (_, r) => new() { Id = r.Id }, (r, e) => new() { Result = e, Id = r.Id });
        Gameplay<CS_Wanted_Leave, SC_Wanted_Leave>(
            Cmd.CsWantedLeave, Cmd.ScWantedLeave, true,
            (ctx, _) => wanted.LeaveWanted(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Bless_Bond_Req, SC_Wanted_Bless_Bond_Res>(
            Cmd.CsWantedBlessBondReq, Cmd.ScWantedBlessBondRes, false,
            (ctx, _) => wanted.GetBlessBond(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Bionics_Req, SC_Wanted_Bionics_Res>(
            Cmd.CsWantedBionicsReq, Cmd.ScWantedBionicsRes, false,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Relics_Req, SC_Wanted_Relics_Res>(
            Cmd.CsWantedRelicsReq, Cmd.ScWantedRelicsRes, false,
            (ctx, _) => wanted.GetRelics(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Adventure_Req, SC_Wanted_Adventure_Res>(
            Cmd.CsWantedAdventureReq, Cmd.ScWantedAdventureRes, false,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Adventure_Change_Req, SC_Wanted_Adventure_Change_Res>(
            Cmd.CsWantedAdventureChangeReq, Cmd.ScWantedAdventureChangeRes, true,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Shop_Req, SC_Wanted_Shop_Res>(
            Cmd.CsWantedShopReq, Cmd.ScWantedShopRes, false,
            (_, r) => new() { Shop = new CmdWantedOneShop { ShopId = r.ShopId } }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Shop_Buy_Req, SC_Wanted_Shop_Buy_Res>(
            Cmd.CsWantedShopBuyReq, Cmd.ScWantedShopBuyRes, true,
            (_, r) => new() { ShopId = r.ShopId }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Revive_Req, SC_Wanted_Revive_Res>(
            Cmd.CsWantedReviveReq, Cmd.ScWantedReviveRes, true,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Recover_Req, SC_Wanted_Recover_Res>(
            Cmd.CsWantedRecoverReq, Cmd.ScWantedRecoverRes, true,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Bionic_Giveup_Req, SC_Wanted_Bionic_Giveup_Rsp>(
            Cmd.CsWantedBionicGiveupReq, Cmd.ScWantedBionicGiveupRsp, true,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Effect_Req, SC_Wanted_Effect_Rsp>(
            Cmd.CsWantedEffectReq, Cmd.ScWantedEffectRsp, false,
            (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Npc_Interact_Req, SC_Wanted_Npc_Interact_Rsp>(
            Cmd.CsWantedNpcInteractReq, Cmd.ScWantedNpcInteractRsp, true,
            (_, r) => new() { NpcId = r.NpcId }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Credit_Data, SC_Wanted_Credit_Data>(
            Cmd.CsWantedCreditData, Cmd.ScWantedCreditData, false,
            (ctx, _) => wanted.GetCreditData(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Credit_Claim, SC_Wanted_Credit_Claim>(
            Cmd.CsWantedCreditClaim, Cmd.ScWantedCreditClaim, true,
            wanted.ClaimCredit, (r, e) => new() { Result = e, AwardId = r.AwardId });
        Gameplay<CS_Wanted_Credit_Claim_All, SC_Wanted_Credit_Claim_All>(
            Cmd.CsWantedCreditClaimAll, Cmd.ScWantedCreditClaimAll, true,
            (ctx, _) => wanted.ClaimAllCredit(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Award_Refresh_Req, SC_Wanted_Award_Refresh_Rsp>(
            Cmd.CsWantedAwardRefreshReq, Cmd.ScWantedAwardRefreshRsp, true,
            (_, r) => new() { WantedId = r.WantedId }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Award_Data_Req, SC_Wanted_Award_Data_Rsp>(
            Cmd.CsWantedAwardDataReq, Cmd.ScWantedAwardDataRsp, false,
            (_, r) => new() { WantedId = r.WantedId }, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Choose_Drop_Set_Req, SC_Wanted_Choose_Drop_Set_Rsp>(
            Cmd.CsWantedChooseDropSetReq, Cmd.ScWantedChooseDropSetRsp, true,
            wanted.SetChooseDrop, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_Choose_Drop_Query_Req, SC_Wanted_Choose_Drop_Query_Rsp>(
            Cmd.CsWantedChooseDropQueryReq, Cmd.ScWantedChooseDropQueryRsp, false,
            wanted.QueryChooseDrop, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_WPSwitch_Set_Req, SC_Wanted_WPSwitch_Set_Rsp>(
            Cmd.CsWantedWpSwitchSetReq, Cmd.ScWantedWpSwitchSetRsp, true,
            wanted.SetSwitch, (_, e) => new() { Result = e });
        Gameplay<CS_Wanted_WPSwitch_Query_Req, SC_Wanted_WPSwitch_Query_Rsp>(
            Cmd.CsWantedWpSwitchQueryReq, Cmd.ScWantedWpSwitchQueryRsp, false,
            (ctx, _) => wanted.QuerySwitches(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Blackboard_Query_Req, SC_Blackboard_Query_Rsp>(
            Cmd.CsBlackboardQueryReq, Cmd.ScBlackboardQueryRsp, false,
            wanted.QueryBlackboard, (r, e) => new() { Result = e, GroupId = r.GroupId });
        Gameplay<CS_Blackboard_Update_Req, SC_Blackboard_Update_Rsp>(
            Cmd.CsBlackboardUpdateReq, Cmd.ScBlackboardUpdateRsp, true,
            wanted.UpdateBlackboard, (_, e) => new() { Result = e });
    }
}
