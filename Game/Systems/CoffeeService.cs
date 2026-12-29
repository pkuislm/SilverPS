using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed class CoffeeService
{
    private readonly ITableManager _tables;

    public CoffeeService(ITableManager tables)
    {
        _tables = tables;
    }

    public SC_Res_Coffee_Stage_Info GetStageInfo(GameplayContext ctx)
    {
        var rsp = new SC_Res_Coffee_Stage_Info { Result = 0 };
        var c = ctx.State.Coffee;
        if (_tables.TryGet("P_CoffeeStage", out _))
        {
            foreach (var row in _tables.Rows<P_CoffeeStage>().OrderBy(static r => r.ID))
            {
                var best = c.StageScores.GetValueOrDefault(row.ID);
                rsp.Stages.Add(new CoffeeStageInfo
                {
                    StageId = row.ID,
                    Status = best > 0 ? 2u : 1u,
                    BestScore = best
                });
            }
        }
        return rsp;
    }

    public SC_Res_Coffee_Start_Stage StartStage(GameplayContext ctx, CS_Req_Coffee_Start_Stage req)
    {
        ctx.State.Coffee.ActiveStageId = req.StageId;
        return new SC_Res_Coffee_Start_Stage { Result = 0, StageId = req.StageId };
    }

    public SC_Res_Coffee_Finish_Stage FinishStage(GameplayContext ctx, CS_Req_Coffee_Finish_Stage req)
    {
        var c = ctx.State.Coffee;
        var isNewBest = !c.StageScores.TryGetValue(req.StageId, out var prev) || req.TotalScore > prev;
        if (isNewBest) c.StageScores[req.StageId] = req.TotalScore;
        c.FinishCount++;
        ctx.State.CoffeeFinishCount = c.FinishCount;
        return new SC_Res_Coffee_Finish_Stage
        {
            Result = 0,
            StageId = req.StageId,
            TotalScore = req.TotalScore,
            IndexStar = { req.IndexStar },
            IsNewBest = isNewBest
        };
    }

    public SC_Res_Coffee_Claim_Reward ClaimReward(GameplayContext ctx, CS_Req_Coffee_Claim_Reward req)
    {
        ctx.State.Coffee.ClaimedStageRewards.Add(req.StageId);
        return new SC_Res_Coffee_Claim_Reward { Result = 0 };
    }

    public SC_Res_Coffee_Get_Active_Stage GetActiveStage(GameplayContext ctx) =>
        new() { Result = 0, StageId = ctx.State.Coffee.ActiveStageId };
}
