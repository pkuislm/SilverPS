using Pb.Network;
using SilverPalace.Game.Quests;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterCases(QuestService quests)
    {
        Gameplay<CS_Case_Data, SC_Case_Data>(Cmd.CsCaseData, Cmd.ScCaseData,
            false, quests.CaseData, (_, _) => new());
        Gameplay<CS_Case_Clue_Put, SC_Case_Clue_Put>(Cmd.CsCaseCluePut, Cmd.ScCaseCluePut,
            true, quests.PutClues, (_, e) => new() { Result = e });
        Gameplay<CS_Case_Mark_Video_Played_Req, SC_Case_Mark_Video_Played_Rsp>(
            Cmd.CsCaseMarkVideoPlayedReq, Cmd.ScCaseMarkVideoPlayedRsp, true,
            quests.MarkCaseVideoPlayed, (r, e) => new() { Result = e, CaseId = r.CaseId, VideoPlayid = r.VideoPlayid });
    }
}
