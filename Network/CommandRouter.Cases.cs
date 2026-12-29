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
        Gameplay<CS_Case_Evidence_Decrypted, SC_Case_Evidence_Decrypted>(
            Cmd.CsCaseEvidenceDecrypted, Cmd.ScCaseEvidenceDecrypted, true,
            quests.DecryptCaseEvidence, (r, e) => new() { Result = e, EvidenceId = r.EvidenceId });
        Gameplay<CS_Case_Back_Req, SC_Case_Back_Rsp>(
            Cmd.CsCaseBackReq, Cmd.ScCaseBackRsp, true,
            quests.BackCase, (r, e) => new() { Result = e, BackType = r.BackType });
        Gameplay<CS_Case_Publish_Req, SC_Case_Publish_Rsp>(
            Cmd.CsCasePublishReq, Cmd.ScCasePublishRsp, true,
            quests.PublishCase, (r, e) => new() { Result = e, CaseId = r.CaseId });
        Gameplay<CS_Case_Claim_Reward_Req, SC_Case_Claim_Reward_Rsp>(
            Cmd.CsCaseClaimRewardReq, Cmd.ScCaseClaimRewardRsp, true,
            quests.ClaimCaseReward, (r, e) => new() { Result = e, CaseId = r.CaseId });
        Gameplay<CS_Case_Clue_UnPut_Req, SC_Case_Clue_UnPut_Rsp>(
            Cmd.CsCaseClueUnputReq, Cmd.ScCaseClueUnputRsp, true,
            quests.UnputClue, (r, e) => new() { Result = e, ClueId = r.ClueId });
        Gameplay<CS_Case_Clue_Deduce_Req, SC_Case_Clue_Deduce_Rsp>(
            Cmd.CsCaseClueDeduceReq, Cmd.ScCaseClueDeduceRsp, true,
            quests.DeduceClues, (r, e) => new() { Result = e, ClueIds = { r.ClueIds } });
    }
}
