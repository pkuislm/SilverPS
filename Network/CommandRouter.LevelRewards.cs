using Pb.Network;
using SilverPalace.Game.Quests;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterLevelRewards(QuestService service)
    {
        Gameplay<CS_Player_Level_Reward_Data_Req, SC_Player_Level_Reward_Data_Rsp>(
            Cmd.CsPlayerLevelRewardDataReq, Cmd.ScPlayerLevelRewardDataRsp, false, service.LevelRewards,
            (_, e) => new() { Result = e });
        Gameplay<CS_Player_Level_Reward_Claim_Req, SC_Player_Level_Reward_Claim_Rsp>(
            Cmd.CsPlayerLevelRewardClaimReq, Cmd.ScPlayerLevelRewardClaimRsp, true, service.ClaimLevelRewards,
            (_, e) => new() { Result = e });
    }
}
