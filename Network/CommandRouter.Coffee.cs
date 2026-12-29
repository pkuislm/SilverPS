using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterCoffee(CoffeeService coffee)
    {
        Gameplay<CS_Req_Coffee_Stage_Info, SC_Res_Coffee_Stage_Info>(
            Cmd.CsReqCoffeeStageInfo, Cmd.ScResCoffeeStageInfo, false,
            (ctx, _) => coffee.GetStageInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Coffee_Start_Stage, SC_Res_Coffee_Start_Stage>(
            Cmd.CsReqCoffeeStartStage, Cmd.ScResCoffeeStartStage, true,
            coffee.StartStage, (r, e) => new() { Result = e, StageId = r.StageId });
        Gameplay<CS_Req_Coffee_Finish_Stage, SC_Res_Coffee_Finish_Stage>(
            Cmd.CsReqCoffeeFinishStage, Cmd.ScResCoffeeFinishStage, true,
            coffee.FinishStage, (r, e) => new() { Result = e, StageId = r.StageId });
        Gameplay<CS_Req_Coffee_Claim_Reward, SC_Res_Coffee_Claim_Reward>(
            Cmd.CsReqCoffeeClaimReward, Cmd.ScResCoffeeClaimReward, true,
            coffee.ClaimReward, (_, e) => new() { Result = e });
        Gameplay<CS_Req_Coffee_Get_Active_Stage, SC_Res_Coffee_Get_Active_Stage>(
            Cmd.CsReqCoffeeGetActiveStage, Cmd.ScResCoffeeGetActiveStage, false,
            (ctx, _) => coffee.GetActiveStage(ctx), (_, e) => new() { Result = e });
    }
}
