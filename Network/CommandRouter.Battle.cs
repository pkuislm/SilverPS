using Pb.Network;
using SilverPalace.Game.Battle;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterBattle(BattleService battle)
    {
        Gameplay<CS_Get_Battle_Data_Req, SC_Get_Battle_Data_Rsp>(Cmd.CsGetBattleDataReq, Cmd.ScGetBattleDataRsp,
            false, battle.GetBattleData, (r, e) => new() { Result = e, BattleKey = r.BattleKey });
        Gameplay<CS_Enter_Battle, SC_Enter_Battle>(Cmd.CsEnterBattle, Cmd.ScEnterBattle,
            false, battle.EnterBattle, (r, e) => new() { Ret = e, BattleType = r.BattleType, BattleFieldId = r.BattleFieldId });
        Gameplay<CS_Start_Battle, SC_Start_Battle>(Cmd.CsStartBattle, Cmd.ScStartBattle,
            false, battle.StartBattle, (r, e) => new() { Ret = e, BattleUid = r.BattleUid, BattleType = r.BattleType, BattleFieldId = r.BattleFieldId });
        Gameplay<CS_Leave_Battle, SC_Leave_Battle>(Cmd.CsLeaveBattle, Cmd.ScLeaveBattle,
            true, (ctx, req) =>
            {
                var rsp = battle.LeaveBattle(ctx, req);
                var colChanged = _gameplay.Collections.OnBattleLeft(ctx, req);
                var regChanged = _gameplay.Regions.OnBattleLeft(ctx, req);
                var patrolChanged = _gameplay.PatrolMonsters.OnBattleLeft(ctx, req);
                if (colChanged || regChanged || patrolChanged)
                    ctx.SessionOnly = false;
                return rsp;
            },
            (r, e) => new() { Ret = e, BattleUid = r.BattleUid, BattleType = r.BattleType, BattleFieldId = r.BattleFieldId, BattleResult = r.BattleResult });
        Gameplay<CS_Clear_Battle_Data_Req, SC_Clear_Battle_Data_Rsp>(Cmd.CsClearBattleDataReq, Cmd.ScClearBattleDataRsp,
            false, battle.ClearBattleData, (_, e) => new() { Result = e });
        Gameplay<CS_Pause_Battle, SC_Pause_Battle>(Cmd.CsPauseBattle, Cmd.ScPauseBattle,
            false, battle.PauseBattle, (r, e) => new() { Result = e, BattleUid = r.BattleUid, BattleType = r.BattleType, BattleFieldId = r.BattleFieldId, Pause = r.Pause });
        Gameplay<CS_All_Battle_Data_Req, SC_All_Battle_Data_Rsp>(Cmd.CsAllBattleDataReq, Cmd.ScAllBattleDataRsp,
            false, battle.AllBattleData, (_, e) => new() { Result = e });
        Gameplay<CS_Battle_Verify_Switch_Query_Req, SC_Battle_Verify_Switch_Query_Rsp>(
            Cmd.CsBattleVerifySwitchQueryReq, Cmd.ScBattleVerifySwitchQueryRsp,
            false, battle.VerifySwitch, (_, _) => new());
        Gameplay<CS_Battle_Log_Report, SC_Battle_Log_Report>(Cmd.CsBattleLogReport, Cmd.ScBattleLogReport,
            false, battle.LogReport, (r, e) => new() { Ret = e, BattleUid = r.BattleUid, SegmentId = r.SegmentId });
    }
}
