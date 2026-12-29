using Pb.Network;
using SilverPalace.Game.Teams;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterTeams(TeamService teams)
    {
        Gameplay<CS_Character_Teams, SC_Character_Teams>(Cmd.CsCharacterTeams, Cmd.ScCharacterTeams,
            false, (ctx, _) => teams.List(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Character_Cur_Team_Req, SC_Character_Cur_Team_Rsp>(Cmd.CsCharacterCurTeamReq,
            Cmd.ScCharacterCurTeamRsp, false, (ctx, _) => new() { CurTeam = teams.Current(ctx) },
            (_, e) => new() { Result = e });
        Gameplay<CS_Character_Update_Team, SC_Character_Update_Team>(Cmd.CsCharacterUpdateTeam,
            Cmd.ScCharacterUpdateTeam, true, teams.Update, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Update_Team_Name, SC_Character_Update_Team>(Cmd.CsCharacterUpdateTeamName,
            Cmd.ScCharacterUpdateTeam, true, teams.Rename, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Switch_Team, SC_Character_Switch_Team>(Cmd.CsCharacterSwitchTeam,
            Cmd.ScCharacterSwitchTeam, true, teams.Switch, (r, e) => new() { TeamId = r.TeamId, Result = e });
        Gameplay<CS_Character_Switch_Member, SC_Character_Switch_Member>(Cmd.CsCharacterSwitchMember,
            Cmd.ScCharacterSwitchMember, true, teams.SwitchMember,
            (r, e) => new() { MemberSlot = r.MemberSlot, Result = e });
        Gameplay<CS_Switch_Main_Character, SC_Switch_Main_Character>(Cmd.CsSwitchMainCharacter,
            Cmd.ScSwitchMainCharacter, true, teams.SwitchMain, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Update_Tmp_Team, SC_Character_Update_Tmp_Team>(Cmd.CsCharacterUpdateTmpTeam,
            Cmd.ScCharacterUpdateTmpTeam, true, teams.UpdateTemporary,
            (r, e) => new() { TeamType = r.TeamType, Result = e });
        Gameplay<CS_Character_Tmp_Team_Query, SC_Character_Tmp_Team_Query>(Cmd.CsCharacterTmpTeamQuery,
            Cmd.ScCharacterTmpTeamQuery, false, teams.QueryTemporary,
            (r, e) => new() { TeamType = r.TeamType, Result = e });
        Gameplay<CS_Set_Tmp_Team_Req, SC_Set_Tmp_Team_Rsp>(Cmd.CsSetTmpTeamReq, Cmd.ScSetTmpTeamRsp,
            true, teams.SetTemporary, (r, e) => new() { TeamType = r.TeamType, Result = e });
        Gameplay<CS_Tmp_Team_Update_Gem_Req, SC_Tmp_Team_Update_Gem_Rsp>(Cmd.CsTmpTeamUpdateGemReq,
            Cmd.ScTmpTeamUpdateGemRsp, true, teams.UpdateGems, (r, e) => new() { TeamType = r.TeamType, Result = e });
        Gameplay<CS_TmpCharacter_List_Req, SC_TmpCharacter_List_Rsp>(Cmd.CsTmpCharacterListReq,
            Cmd.ScTmpCharacterListRsp, false, (ctx, _) => teams.Trials(ctx.Player.TeamSession),
            (_, e) => new() { Result = e });
    }
}
