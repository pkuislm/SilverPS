using Pb.Network;
using SilverPalace.Game.Player;

namespace SilverPalace.Game.Systems;

public sealed class HorseRaceService
{
    public SC_Res_Unlock_Horse_Track UnlockTrack(GameplayContext ctx, CS_Req_Unlock_Horse_Track req)
    {
        ctx.State.HorseRace.UnlockedTracks.Add((uint)req.TrackId);
        return new SC_Res_Unlock_Horse_Track { Result = 0, TrackId = req.TrackId };
    }

    public SC_Res_Join_Horse_Track JoinTrack(GameplayContext ctx, CS_Req_Join_Horse_Track req)
    {
        ctx.State.HorseRace.ActiveTrackId = (uint)req.TrackId;
        return new SC_Res_Join_Horse_Track { Result = 0, TrackId = req.TrackId, CharacterId = req.CharacterId };
    }

    public SC_Res_Horse_Track_Loading_Info LoadingInfo(GameplayContext ctx)
    {
        var tid = ctx.State.HorseRace.ActiveTrackId;
        var best = ctx.State.HorseRace.BestScores.GetValueOrDefault(tid);
        return new SC_Res_Horse_Track_Loading_Info { Result = 0, TrackId = tid, PersonalBest = best };
    }

    public SC_Res_Start_Horse_Race StartRace(GameplayContext ctx, CS_Req_Start_Horse_Race req)
    {
        ctx.State.HorseRace.ActiveTrackId = (uint)req.TrackId;
        return new SC_Res_Start_Horse_Race { Result = 0, TrackId = req.TrackId, CharacterId = req.CharacterId };
    }

    public SC_Res_Submit_Horse_Race_Result SubmitResult(GameplayContext ctx, CS_Req_Submit_Horse_Race_Result req)
    {
        var h = ctx.State.HorseRace;
        var tid = (uint)req.TrackId;
        if (!h.BestScores.TryGetValue(tid, out var best) || req.FinishTime < best)
            h.BestScores[tid] = req.FinishTime;
        h.FinishCount++;
        ctx.State.HorseRaceFinishCount = h.FinishCount;
        return new SC_Res_Submit_Horse_Race_Result { Result = 0, TrackId = req.TrackId, FinishTime = req.FinishTime };
    }

    public SC_Horse_Race_Claim_Replay_Reward_Rsp ClaimReplayReward(GameplayContext ctx, CS_Horse_Race_Claim_Replay_Reward_Req req)
    {
        ctx.State.HorseRace.ClaimedReplayTracks.Add((uint)req.TrackId);
        return new SC_Horse_Race_Claim_Replay_Reward_Rsp { Result = 0 };
    }
}
