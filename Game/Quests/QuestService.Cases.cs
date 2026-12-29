using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using Code = Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Quests;

public sealed class CaseProgress
{
    public bool Received { get; set; }
    public Dictionary<uint, ulong> GainTimes { get; set; } = [];
    public Dictionary<uint, uint> Slots { get; set; } = [];
    public List<uint> Completed { get; set; } = [];
    public uint FinishedPhase => Completed.LastOrDefault();

    internal ClueStatus Clue(uint id) => new()
    {
        ClueId = id, GainTime = GainTimes[id], NodeId = Slots.GetValueOrDefault(id),
        OnSlot = Slots.ContainsKey(id), Deduced = Slots.ContainsKey(id)
    };

    internal ProcessingCase Snapshot(uint id) => new()
    {
        CaseId = id, FinishedPhase = FinishedPhase, ClueStatus = { GainTimes.Keys.Select(Clue) }
    };
}

public sealed partial class QuestService
{
    public SC_Case_Data CaseData(GameplayContext ctx, CS_Case_Data req)
    {
        var result = new SC_Case_Data();
        foreach (var (id, progress) in ctx.State.Quests.Cases)
            if (progress.Received) result.ProcessingCase.Add(progress.Snapshot(id));
        return result;
    }

    private bool CaseStageReady(GameplayContext ctx, uint stage) =>
        tables.TryGet<P_CaseStageTable>(stage, out var row) &&
        ctx.State.Quests.Cases.TryGetValue(row.CaseID, out var progress) && progress.Received &&
        progress.Completed.Contains(stage);

    private void ApplyCaseAction(GameplayContext ctx, QuestAction action)
    {
        if (action.Server == 7)
        {
            ReceiveCase(ctx, action.Argument);
            return;
        }
        if (action.Server == 34)
        {
            ReceiveCase(ctx, action.Argument);
            if (action.Second != 0 &&
                tables.TryGet<P_CaseTable>(action.Argument, out var caseCfg) &&
                tables.TryGet<P_CaseStageTable>(action.Second, out var stageRow) &&
                stageRow.CaseID == caseCfg.ID &&
                ctx.State.Quests.Cases.TryGetValue(caseCfg.ID, out var caseProg) &&
                !caseProg.Completed.Contains(stageRow.ID))
            {
                caseProg.Completed.Add(stageRow.ID);
                var now = checked((ulong)clock.GetUtcNow().ToUnixTimeSeconds());
                foreach (var clueId in stageRow.GiveClueIDList)
                {
                    if (clueId != 0 && caseProg.GainTimes.TryAdd(clueId, now))
                        ctx.Notify(Cmd.ScCaseNewClueNtf, new SC_Case_NewClue_Ntf { ClueId = clueId, GainTime = now });
                }
                var reminder = stageRow.Reminder != 0
                    ? new CaseReminder { IsReminder = true, ReminderPhase = stageRow.ID }
                    : new CaseReminder();
                ctx.Notify(Cmd.ScCaseUpdateNtf, new SC_Case_Update_Ntf
                {
                    ProcessingCase = caseProg.Snapshot(caseCfg.ID),
                    ReminderInfo = reminder
                });
                AdvanceCase(ctx, caseCfg, caseProg);
            }
            return;
        }
        foreach (var text in action.Param.Split('#'))
        {
            if (!uint.TryParse(text, out var id) || !tables.TryGet<P_CaseClueTable>(id, out var clue))
                throw new RuleViolation(Code.EnmTextCaseClueNotExist);
            ReceiveCase(ctx, clue.CaseID, clue);
        }
    }

    private void ReceiveCase(GameplayContext ctx, uint id, P_CaseClueTable? clue = null)
    {
        if (!tables.TryGet<P_CaseTable>(id, out var config)) throw new RuleViolation(Code.EnmTextCaseConfNotFound);
        var cases = ctx.State.Quests.Cases;
        if (!cases.TryGetValue(id, out var progress)) cases[id] = progress = new();
        if (clue != null)
        {
            var now = checked((ulong)clock.GetUtcNow().ToUnixTimeSeconds());
            if (!progress.GainTimes.TryAdd(clue.ID, now)) return;
            if (progress.Received)
                ctx.Notify(Cmd.ScCaseNewClueNtf, new SC_Case_NewClue_Ntf { ClueId = clue.ID, GainTime = now });
            if (clue.AutoUnlockCase == 0) return;
        }
        if (progress.Received) return;
        progress.Received = true;
        ctx.Notify(Cmd.ScCaseReceiveNtf, new SC_Case_Receive_Ntf
        {
            CaseId = id, ClueStatus = { progress.GainTimes.Keys.Select(progress.Clue) }
        });
        AdvanceCase(ctx, config, progress);
    }

    // Follow a single automatic path. Task, publication and branching stages have separate triggers.
    private P_CaseStageTable? NextAutomatic(P_CaseTable config, CaseProgress progress)
    {
        if (config.MultiEnding != 0) return null;
        var id = config.StartStage;
        if (progress.FinishedPhase != 0)
        {
            var next = tables.Get<P_CaseStageTable>(progress.FinishedPhase).NextStageList;
            if (next.Count != 1) return null;
            id = next[0];
        }
        if (id == 0) return null;
        if (!tables.TryGet<P_CaseStageTable>(id, out var stage) || stage.CaseID != config.ID ||
            progress.Completed.Contains(id)) throw new RuleViolation(Code.EnmTextCaseStageConfInvalid);
        return stage.StageAdvanceType == 1 && stage.GiveClueIDList.Count == 0 && stage.AfterTaskID.Count == 0
            ? stage : null;
    }

    private void AdvanceCase(GameplayContext ctx, P_CaseTable config, CaseProgress progress)
    {
        var previous = progress.FinishedPhase;
        var reminder = new CaseReminder();
        while (NextAutomatic(config, progress) is { } stage && stage.ClueIDList.All(progress.Slots.ContainsKey))
        {
            progress.Completed.Add(stage.ID);
            if (stage.Reminder != 0) reminder = new() { IsReminder = true, ReminderPhase = stage.ID };
        }
        if (progress.FinishedPhase != previous)
            ctx.Notify(Cmd.ScCaseUpdateNtf, new SC_Case_Update_Ntf
            {
                ProcessingCase = progress.Snapshot(config.ID), ReminderInfo = reminder
            });
    }

    public SC_Case_Clue_Put PutClues(GameplayContext ctx, CS_Case_Clue_Put req)
    {
        if (req.Clues.Count is 0 or > (int)EnmSizeLimit.MaxCluesLen)
            throw new RuleViolation(Code.EnmTextParamNotValid);
        if (!tables.TryGet<P_CaseClueTable>(req.Clues[0].ClueId, out var first))
            throw new RuleViolation(Code.EnmTextCaseClueNotExist);
        if (!ctx.State.Quests.Cases.TryGetValue(first.CaseID, out var progress) || !progress.Received)
            throw new RuleViolation(Code.EnmTextCaseNotExist);
        var config = tables.Get<P_CaseTable>(first.CaseID);
        var stage = NextAutomatic(config, progress);
        var result = new SC_Case_Clue_Put { CaseId = first.CaseID };
        foreach (var request in req.Clues)
        {
            if (request.ClueId > uint.MaxValue || !progress.GainTimes.ContainsKey((uint)request.ClueId))
                throw new RuleViolation(Code.EnmTextCaseClueNotExist);
            var id = (uint)request.ClueId;
            if (progress.Slots.ContainsKey(id)) throw new RuleViolation(Code.EnmTextCaseClueAlreadyPut);
            if (stage == null || !stage.ClueIDList.Contains(id)) throw new RuleViolation(Code.EnmTextCaseNotDeduction);
            // The client submits zero for automatic node selection on a single-ending board.
            var nodes = tables.Row("C_CaseClueUITable", id)?.GetList<uint>("NodeID");
            if (nodes == null || nodes.Count != 1) throw new RuleViolation(Code.EnmTextCaseStageConfInvalid);
            var node = nodes[0];
            if ((request.NodeId != 0 && request.NodeId != node) || progress.Slots.ContainsValue(node))
                throw new RuleViolation(Code.EnmTextCaseClueNodeConflict);
            progress.Slots.Add(id, node);
            result.Clues.Add(progress.Clue(id));
        }
        var before = Pending(ctx.State);
        AdvanceCase(ctx, config, progress);
        result.FinishedPhase = progress.FinishedPhase;
        Resolve(ctx);
        OfferChanges(ctx, before);
        return result;
    }

    public SC_Case_Mark_Video_Played_Rsp MarkCaseVideoPlayed(GameplayContext ctx, CS_Case_Mark_Video_Played_Req req)
    {
        if (req.VideoPlayid != 0)
            ctx.State.PlayedCaseVideos.Add(req.VideoPlayid);
        return new SC_Case_Mark_Video_Played_Rsp
        {
            Result = 0,
            CaseId = req.CaseId,
            VideoPlayid = req.VideoPlayid
        };
    }

    public SC_Case_Evidence_Decrypted DecryptCaseEvidence(GameplayContext ctx, CS_Case_Evidence_Decrypted req)
    {
        ctx.State.DecryptedEvidences.Add(req.EvidenceId);
        return new SC_Case_Evidence_Decrypted { Result = 0, EvidenceId = req.EvidenceId };
    }

    public SC_Case_Back_Rsp BackCase(GameplayContext ctx, CS_Case_Back_Req req)
    {
        var cid = (uint)req.CaseId;
        var rsp = new SC_Case_Back_Rsp { Result = 0, BackType = req.BackType };
        if (ctx.State.Quests.Cases.TryGetValue(cid, out var progress))
            rsp.ProcessingCase = progress.Snapshot(cid);
        else
            rsp.ProcessingCase = new ProcessingCase { CaseId = cid };
        return rsp;
    }

    public SC_Case_Publish_Rsp PublishCase(GameplayContext ctx, CS_Case_Publish_Req req)
    {
        var cid = (uint)req.CaseId;
        var already = !ctx.State.PublishedCases.Add(cid);
        var phase = ctx.State.Quests.Cases.TryGetValue(cid, out var progress) ? progress.FinishedPhase : 0u;
        return new SC_Case_Publish_Rsp
        {
            Result = 0,
            CaseId = req.CaseId,
            AlreadyPublished = already,
            PublishPhase = phase
        };
    }

    public SC_Case_Claim_Reward_Rsp ClaimCaseReward(GameplayContext ctx, CS_Case_Claim_Reward_Req req)
    {
        var cid = (uint)req.CaseId;
        var rsp = new SC_Case_Claim_Reward_Rsp { Result = 0, CaseId = req.CaseId };
        if (tables.TryGet<P_CaseTable>(cid, out var cfg) &&
            cfg.Reward != 0 &&
            ctx.State.ClaimedCaseRewards.Add(cid))
        {
            // P_CaseTable.Reward may reference a drop id or item id
            if (tables.TryGet<P_ItemTable>(cfg.Reward, out _))
            {
                ctx.Change(cfg.Reward, 1, (int)EnmItemReason.EnmItemChangeCaseReward);
                rsp.RewardItems.Add(new ItemIdCount { ItemId = cfg.Reward, Count = 1 });
            }
        }
        return rsp;
    }

    public SC_Case_Clue_UnPut_Rsp UnputClue(GameplayContext ctx, CS_Case_Clue_UnPut_Req req)
    {
        ulong caseId = 0;
        if (tables.TryGet<P_CaseClueTable>((uint)req.ClueId, out var clue))
        {
            caseId = clue.CaseID;
            if (ctx.State.Quests.Cases.TryGetValue(clue.CaseID, out var progress))
                progress.Slots.Remove((uint)req.ClueId);
        }
        return new SC_Case_Clue_UnPut_Rsp { Result = 0, ClueId = req.ClueId, CaseId = caseId };
    }

    public SC_Case_Clue_Deduce_Rsp DeduceClues(GameplayContext ctx, CS_Case_Clue_Deduce_Req req)
    {
        ulong caseId = 0;
        if (req.ClueIds.Count > 0 && tables.TryGet<P_CaseClueTable>((uint)req.ClueIds[0], out var first))
        {
            caseId = first.CaseID;
            if (ctx.State.Quests.Cases.TryGetValue(first.CaseID, out var progress) && progress.Received)
            {
                var before = Pending(ctx.State);
                var cfg = tables.Get<P_CaseTable>(first.CaseID);
                AdvanceCase(ctx, cfg, progress);
                Resolve(ctx);
                OfferChanges(ctx, before);
            }
        }
        return new SC_Case_Clue_Deduce_Rsp
        {
            Result = 0,
            CaseId = caseId,
            ClueIds = { req.ClueIds }
        };
    }
}
