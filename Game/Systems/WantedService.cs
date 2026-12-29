using Pb.Network;
using SilverPalace.Game.Player;

namespace SilverPalace.Game.Systems;

public sealed class WantedService
{
    public SC_Wanted_Talent_Rsp GetTalents(GameplayContext ctx)
    {
        var w = ctx.State.Wanted;
        return new SC_Wanted_Talent_Rsp
        {
            Result = 0,
            TalentList =
            {
                new OneWantedTalent
                {
                    Id = 1,
                    NodeActived = { w.ActiveTalents.Order() },
                    Points = w.TalentPoints,
                    PointsUsed = (uint)w.ActiveTalents.Count
                }
            }
        };
    }

    public SC_Wanted_Talent_Active_Rsp ActivateTalent(GameplayContext ctx, CS_Wanted_Talent_Active_Req req)
    {
        ctx.State.Wanted.ActiveTalents.Add(req.NodeId);
        return new SC_Wanted_Talent_Active_Rsp { Result = 0, NodeId = req.NodeId };
    }

    public SC_Wanted_Talent_Reset_Rsp ResetTalent(GameplayContext ctx, CS_Wanted_Talent_Reset_Req req)
    {
        ctx.State.Wanted.ActiveTalents.Clear();
        return new SC_Wanted_Talent_Reset_Rsp
        {
            Result = 0,
            Talent = new OneWantedTalent { Id = req.TalentId, Points = ctx.State.Wanted.TalentPoints }
        };
    }

    public SC_Wanted_Gem_Chain_Rsp GetGemChain() =>
        new() { Result = 0, GemChain = new CmdWantedGemChain() };

    public SC_Wanted_Gems_Rsp GetGems(GameplayContext ctx)
    {
        var rsp = new SC_Wanted_Gems_Rsp { Result = 0 };
        foreach (var gid in ctx.State.Wanted.OwnedGems.Order())
            rsp.Gems.Add(new WantedGem { GemId = gid, Level = 1 });
        return rsp;
    }

    public SC_Wanted_Gem_Evolve_Rsp EvolveGem(GameplayContext ctx, CS_Wanted_Gem_Evolve_Req req)
    {
        var src = req.EvolveInfo?.SrcGemId ?? 0u;
        var target = req.EvolveInfo?.TargetGemId ?? src;
        if (target != 0) ctx.State.Wanted.OwnedGems.Add(target);
        return new SC_Wanted_Gem_Evolve_Rsp
        {
            Result = 0,
            SrcGemId = src,
            TargetGemInfo = new WantedResultGem { GemId = target, Level = 1 },
            IsFinish = true
        };
    }

    public SC_Wanted_Gem_Merge_Rsp MergeGem(GameplayContext ctx, CS_Wanted_Gem_Merge_Req req)
    {
        var target = req.MergeInfo?.TargetGemId ?? 0u;
        if (target != 0) ctx.State.Wanted.OwnedGems.Add(target);
        return new SC_Wanted_Gem_Merge_Rsp
        {
            Result = 0,
            MergeInfo = req.MergeInfo,
            TargetGemInfo = new WantedResultGem { GemId = target, Level = 1 },
            IsFinish = true
        };
    }

    public SC_Wanted_Outside_Data GetOutsideData(GameplayContext ctx)
    {
        var w = ctx.State.Wanted;
        var rsp = new SC_Wanted_Outside_Data { Result = 0, StaminaWeekFreeRemaining = w.Stamina };
        foreach (var (eid, val) in w.ChooseDrops)
            rsp.ChooseDrops.Add(new CmdWantedChooseDrop { EntryId = eid, Indexes = { val } });
        foreach (var (id, val) in w.Switches)
            rsp.Switches.Add(new CmdWantedSwitch { Id = id, Value = val });
        return rsp;
    }

    public SC_Enter_Wanted EnterWanted(GameplayContext ctx, CS_Enter_Wanted req)
    {
        var w = ctx.State.Wanted;
        w.ActiveEntryId = req.Id;
        w.Step = 1;
        return new SC_Enter_Wanted { Result = 0 };
    }

    public SC_Wanted_Inside_Data GetInsideData(GameplayContext ctx, CS_Wanted_Inside_Data req)
    {
        var w = ctx.State.Wanted;
        var rsp = new SC_Wanted_Inside_Data
        {
            Result = 0,
            WantedId = req.WantedId != 0 ? req.WantedId : w.ActiveEntryId,
            StepData = new CmdWantedStep { Step = Math.Max(1u, w.Step) },
            MaxStep = Math.Max(1u, w.Step),
            StaminaWeekFreeRemaining = w.Stamina
        };
        foreach (var (id, val) in w.Switches)
            rsp.Switches.Add(new CmdWantedSwitch { Id = id, Value = val });
        return rsp;
    }

    public SC_Wanted_Choose_Award ChooseAward(GameplayContext ctx, CS_Wanted_Choose_Award req)
    {
        ctx.State.Wanted.Step++;
        return new SC_Wanted_Choose_Award
        {
            Result = 0,
            StepAwardId = req.StepAwardId,
            Award = req.Award,
            Finish = true,
            StepAwardUid = req.StepAwardUid
        };
    }

    public SC_Wanted_Over OverWanted(GameplayContext ctx, CS_Wanted_Over req)
    {
        var w = ctx.State.Wanted;
        var id = req.WantedId != 0 ? req.WantedId : w.ActiveEntryId;
        w.FinishCount++;
        if (id != 0)
        {
            w.PassedIds.Add(id);
            ctx.State.WantedPassedIds.Add(id);
        }
        ctx.State.WantedFinishCount = w.FinishCount;
        w.ActiveEntryId = 0;
        w.Step = 0;
        return new SC_Wanted_Over
        {
            Result = 0,
            WantedId = id,
            Victory = true,
            FinishCount = (uint)w.FinishCount,
            Resource = BuildResource(w)
        };
    }

    public SC_Wanted_Leave LeaveWanted(GameplayContext ctx)
    {
        ctx.State.Wanted.ActiveEntryId = 0;
        return new SC_Wanted_Leave { Result = 0 };
    }

    public SC_Wanted_Bless_Bond_Res GetBlessBond(GameplayContext ctx) =>
        new() { Result = 0, BlessIds = { ctx.State.Wanted.Blessings } };

    public SC_Wanted_Relics_Res GetRelics(GameplayContext ctx) =>
        new() { Result = 0, RelicsIds = { ctx.State.Wanted.Relics } };

    public SC_Wanted_Credit_Data GetCreditData(GameplayContext ctx)
    {
        var w = ctx.State.Wanted;
        return new SC_Wanted_Credit_Data
        {
            Result = 0,
            WeeklyCredit = w.CreditExp,
            CreditGroupId = 1,
            CreditClaimed = { w.ClaimedCreditLevels.Order() },
            CreditMaxWeek = 1000
        };
    }

    public SC_Wanted_Credit_Claim ClaimCredit(GameplayContext ctx, CS_Wanted_Credit_Claim req)
    {
        ctx.State.Wanted.ClaimedCreditLevels.Add(req.AwardId);
        return new SC_Wanted_Credit_Claim { Result = 0, AwardId = req.AwardId };
    }

    public SC_Wanted_Credit_Claim_All ClaimAllCredit(GameplayContext ctx) =>
        new() { Result = 0, CreditClaimed = { ctx.State.Wanted.ClaimedCreditLevels.Order() } };

    public SC_Wanted_Choose_Drop_Set_Rsp SetChooseDrop(GameplayContext ctx, CS_Wanted_Choose_Drop_Set_Req req)
    {
        var idx = req.Indexes.FirstOrDefault();
        ctx.State.Wanted.ChooseDrops[req.EntryId] = idx;
        return new SC_Wanted_Choose_Drop_Set_Rsp
        {
            Result = 0,
            ChooseDrop = new CmdWantedChooseDrop { EntryId = req.EntryId, Indexes = { req.Indexes } }
        };
    }

    public SC_Wanted_Choose_Drop_Query_Rsp QueryChooseDrop(GameplayContext ctx, CS_Wanted_Choose_Drop_Query_Req req)
    {
        var rsp = new SC_Wanted_Choose_Drop_Query_Rsp { Result = 0 };
        foreach (var (eid, val) in ctx.State.Wanted.ChooseDrops)
            if (req.EntryId == 0 || eid == req.EntryId)
                rsp.ChooseDrops.Add(new CmdWantedChooseDrop { EntryId = eid, Indexes = { val } });
        return rsp;
    }

    public SC_Wanted_WPSwitch_Set_Rsp SetSwitch(GameplayContext ctx, CS_Wanted_WPSwitch_Set_Req req)
    {
        ctx.State.Wanted.Switches[req.Id] = req.Value;
        return new SC_Wanted_WPSwitch_Set_Rsp { Result = 0, Id = req.Id, Value = req.Value };
    }

    public SC_Wanted_WPSwitch_Query_Rsp QuerySwitches(GameplayContext ctx)
    {
        var rsp = new SC_Wanted_WPSwitch_Query_Rsp { Result = 0 };
        foreach (var (id, val) in ctx.State.Wanted.Switches)
            rsp.Switches.Add(new CmdWantedSwitch { Id = id, Value = val });
        return rsp;
    }

    public SC_Blackboard_Query_Rsp QueryBlackboard(GameplayContext ctx, CS_Blackboard_Query_Req req) =>
        new() { Result = 0, GroupId = req.GroupId };

    public SC_Blackboard_Update_Rsp UpdateBlackboard(GameplayContext ctx, CS_Blackboard_Update_Req req)
    {
        ctx.State.Blackboard[req.GroupId.ToString()] = req.Chars.Count.ToString();
        return new SC_Blackboard_Update_Rsp { Result = 0 };
    }

    private static CmdWantedResource BuildResource(SavedWantedState w) => new()
    {
        BlessIds = { w.Blessings },
        RelicsIds = { w.Relics }
    };
}
