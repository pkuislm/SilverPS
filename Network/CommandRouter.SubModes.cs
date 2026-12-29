using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterSubModes(SubModesService subModes)
    {
        // Hunt
        Gameplay<CS_Hunt_Book_Query_Req, SC_Hunt_Book_Query_Rsp>(
            Cmd.CsHuntBookQueryReq, Cmd.ScHuntBookQueryRsp, false,
            (ctx, _) => subModes.GetHuntBook(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Hunt_Board_Query_Req, SC_Hunt_Board_Query_Rsp>(
            Cmd.CsHuntBoardQueryReq, Cmd.ScHuntBoardQueryRsp, false,
            subModes.GetHuntBoard, (_, e) => new() { Result = e });
        Gameplay<CS_Hunt_Accept_Req, SC_Hunt_Accept_Rsp>(
            Cmd.CsHuntAcceptReq, Cmd.ScHuntAcceptRsp, true,
            subModes.AcceptHunt, (r, e) => new() { Result = e, HuntId = r.HuntId });
        Gameplay<CS_Hunt_Activate_Req, SC_Hunt_Activate_Rsp>(
            Cmd.CsHuntActivateReq, Cmd.ScHuntActivateRsp, true,
            subModes.ActivateHunt, (r, e) => new() { Result = e, HuntId = r.HuntId });
        Gameplay<CS_Hunt_GiveUp_Req, SC_Hunt_GiveUp_Rsp>(
            Cmd.CsHuntGiveupReq, Cmd.ScHuntGiveupRsp, true,
            subModes.GiveUpHunt, (r, e) => new() { Result = e, HuntId = r.HuntId });
        Gameplay<CS_Hunt_Board_Column_SpeedUp_Req, SC_Hunt_Board_Column_SpeedUp_Rsp>(
            Cmd.CsHuntBoardColumnSpeedupReq, Cmd.ScHuntBoardColumnSpeedupRsp, true,
            subModes.SpeedUpHuntColumn, (_, e) => new() { Result = e });
        Gameplay<CS_Hunt_Unlock_Stage_Req, SC_Hunt_Unlock_Stage_Rsp>(
            Cmd.CsHuntUnlockStageReq, Cmd.ScHuntUnlockStageRsp, true,
            subModes.UnlockHuntStage, (_, e) => new() { Result = e });

        // Silver Creatures
        Gameplay<CS_Silver_Creature_Req, SC_Silver_Creature_Rsp>(
            Cmd.CsSilverCreatureReq, Cmd.ScSilverCreatureRsp, false,
            (ctx, _) => subModes.GetSilverCreatures(ctx), (_, e) => new() { Result = e });
        OneWayGameplay<CS_Req_Silver_Creature_In_Battle>(Cmd.CsReqSilverCreatureInBattle, false, (_, _) => { });
        OneWayGameplay<CS_Req_Silver_Creature_Leave_Battle>(Cmd.CsReqSilverCreatureLeaveBattle, false, (_, _) => { });
    }
}
