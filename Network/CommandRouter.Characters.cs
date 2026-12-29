using Pb.Network;
using SilverPalace.Game.Characters;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterCharacters(CharacterService characters)
    {
        Gameplay<CS_Character_List_Req, SC_Character_List_Rsp>(Cmd.CsReqCharacterList, Cmd.ScResCharacterList,
            false, characters.List, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Level_Up, SC_Character_Level_Up>(Cmd.CsReqCharacterLevelUp, Cmd.ScResCharacterLevelUp,
            true, characters.LevelUp, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Level_Break, SC_Character_Level_Break>(Cmd.CsCharacterLevelBreak, Cmd.ScCharacterLevelBreak,
            true, characters.Break, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Break_Reward_Claim, SC_Character_Break_Reward_Claim>(
            Cmd.CsCharacterBreakRewardClaim, Cmd.ScCharacterBreakRewardClaim, true,
            characters.Claim, (_, e) => new() { Result = e });
        Gameplay<CS_Character_Guide_Book_Req, SC_Character_Guide_Book_Rsp>(
            Cmd.CsCharacterGuideBookReq, Cmd.ScCharacterGuideBookRsp, false,
            characters.Guide, (_, e) => new() { Result = e });
        Gameplay<CS_Change_Guiding_Character_Req, SC_Change_Guiding_Character_Rsp>(
            Cmd.CsChangeGuidingCharacterReq, Cmd.ScChangeGuidingCharacterRsp, true,
            characters.SetGuide, (r, e) => new() { Result = e, CharacterId = r.CharacterId });
        Gameplay<CS_Change_Material_Switch_Req, SC_Change_Material_Switch_Rsp>(
            Cmd.CsChangeMaterialSwitchReq, Cmd.ScChangeMaterialSwitchRsp, true,
            characters.SetSwitch, (r, e) => new() { Result = e, MaterialSwitchState = r.MaterialSwitchState });
        Gameplay<CS_Character_Change_Skin_Req, SC_Character_Change_Skin_Rsp>(
            Cmd.CsCharacterChangeSkinReq, Cmd.ScCharacterChangeSkinRsp, true,
            characters.ChangeSkin, (r, e) => new() { Result = e, InstId = r.InstId, SkinId = r.SkinId });
        Gameplay<CS_Talent_Query, SC_Talent_Query>(Cmd.CsTalentQuery, Cmd.ScTalentQuery,
            false, characters.Talents, (_, e) => new() { Result = e });
        Gameplay<CS_Talent_Level_Up, SC_Talent_Level_Up>(Cmd.CsTalentLevelUp, Cmd.ScTalentLevelUp,
            true, characters.UpgradeTalent, (r, e) => new() { Result = e, InstId = r.InstId });
        Gameplay<CS_Constellation_Query_Req, SC_Constellation_Query_Rsp>(
            Cmd.CsConstellationQueryReq, Cmd.ScConstellationQueryRsp, false,
            characters.Constellations, (_, e) => new() { Result = e });
        Gameplay<CS_Constellation_Active_Req, SC_Constellation_Active_Rsp>(
            Cmd.CsConstellationActiveReq, Cmd.ScConstellationActiveRsp, true,
            characters.Activate, (_, e) => new() { Result = e });
        Gameplay<CS_Outside_Attrib_Query, SC_Outside_Attrib_Query>(Cmd.CsOutsideAttribQuery, Cmd.ScOutsideAttribQuery,
            false, characters.QueryAttributes, (_, e) => new() { Result = e });
        Gameplay<CS_Outside_Attrib_Details_Query_Req, SC_Outside_Attrib_Details_Query_Rsp>(
            Cmd.CsOutsideAttribDetailsQueryReq, Cmd.ScOutsideAttribDetailsQueryRsp, false,
            characters.Details, (r, e) => new() { Result = e, InstId = r.InstId });
        Gameplay<CS_Character_Heal_Req, SC_Character_Heal_Res>(
            Cmd.CsCharacterHealReq, Cmd.ScCharacterHealRes, true,
            characters.HealAll, (_, e) => new() { Result = e });
    }
}
