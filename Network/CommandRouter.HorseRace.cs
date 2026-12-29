using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterHorseRace(HorseRaceService horseRace)
    {
        Gameplay<CS_Req_Unlock_Horse_Track, SC_Res_Unlock_Horse_Track>(
            Cmd.CsReqUnlockHorseTrack, Cmd.ScResUnlockHorseTrack, true,
            horseRace.UnlockTrack, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Join_Horse_Track, SC_Res_Join_Horse_Track>(
            Cmd.CsReqJoinHorseTrack, Cmd.ScResJoinHorseTrack, true,
            horseRace.JoinTrack, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Horse_Track_Loading_Info, SC_Res_Horse_Track_Loading_Info>(
            Cmd.CsReqHorseTrackLoadingInfo, Cmd.ScResHorseTrackLoadingInfo, false,
            (ctx, _) => horseRace.LoadingInfo(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Req_Start_Horse_Race, SC_Res_Start_Horse_Race>(
            Cmd.CsReqStartHorseRace, Cmd.ScResStartHorseRace, true,
            horseRace.StartRace, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Submit_Horse_Race_Result, SC_Res_Submit_Horse_Race_Result>(
            Cmd.CsReqSubmitHorseRaceResult, Cmd.ScResSubmitHorseRaceResult, true,
            horseRace.SubmitResult, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Pause_Horse_Race, SC_Res_Pause_Horse_Race>(
            Cmd.CsReqPauseHorseRace, Cmd.ScResPauseHorseRace, false,
            (_, r) => new() { TrackId = r.TrackId }, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Unpause_Horse_Race, SC_Res_Unpause_Horse_Race>(
            Cmd.CsReqUnpauseHorseRace, Cmd.ScResUnpauseHorseRace, false,
            (_, r) => new() { TrackId = r.TrackId }, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Req_Report_Npc_Finish, SC_Res_Report_Npc_Finish>(
            Cmd.CsReqReportNpcFinish, Cmd.ScResReportNpcFinish, false,
            (_, r) => new() { TrackId = r.TrackId, NpcId = r.NpcId }, (r, e) => new() { Result = e, TrackId = r.TrackId });
        Gameplay<CS_Horse_Race_Claim_Replay_Reward_Req, SC_Horse_Race_Claim_Replay_Reward_Rsp>(
            Cmd.CsHorseRaceClaimReplayRewardReq, Cmd.ScHorseRaceClaimReplayRewardRsp, true,
            horseRace.ClaimReplayReward, (_, e) => new() { Result = e });
    }
}
