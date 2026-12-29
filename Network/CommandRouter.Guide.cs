using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterGuide(GachaService gacha)
    {
        Gameplay<CS_Get_Pool_Info, SC_Get_Pool_Info>(Cmd.CsGetPoolInfoReq, Cmd.ScGetPoolInfoAck,
            false, gacha.GetPools, (_, e) => new() { Result = e });
        Gameplay<CS_Do_Gacha, SC_Do_Gacha_Result>(Cmd.CsDoGachaReq, Cmd.ScGachaResult,
            true, gacha.Draw, (_, e) => new() { Result = e });
        Gameplay<CS_Gacha_Rebate_Claim_Req, SC_Gacha_Rebate_Claim_Rsp>(
            Cmd.CsGachaRebateClaimReq, Cmd.ScGachaRebateClaimRsp,
            true, gacha.ClaimRebate, (_, e) => new() { Result = e });
        Gameplay<CS_Gacha_Self_Select_Claim_Req, SC_Gacha_Self_Select_Claim_Rsp>(
            Cmd.CsGachaSelfSelectClaimReq, Cmd.ScGachaSelfSelectClaimRsp,
            true, gacha.ClaimSelfSelect, (_, e) => new() { Result = e });
    }
}
