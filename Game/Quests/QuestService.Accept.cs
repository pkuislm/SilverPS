using System.Globalization;
using Pb.Network;
using SilverPalace.Game.Player;
using Code = Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;
using Kind = Pb.Network.ETaskAcceptInfoNtfType;
using Update = Pb.Network.EnmTaskActionUpdateType;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    private bool Satisfied(GameplayState state, uint id)
    {
        if (id == 0) return true;
        if (!_config.Conditions.TryGetValue(id, out var cond)) return false;
        var args = cond.ConditionParams;
        uint Number(int i) => uint.Parse(args[i].ToStringUtf8(), CultureInfo.InvariantCulture);
        return cond.ConditionType switch
        {
            1 or 2 or 3 => state.Quests.Conditions.Contains(id),
            4 => state.TeamLevel >= Number(0),
            5 => state.Quests.Finished.Contains(new(Number(0), Number(1))),
            7 => clock.GetUtcNow().UtcDateTime.ToOADate() >=
                 double.Parse(args[0].ToStringUtf8(), CultureInfo.InvariantCulture),
            _ => false
        };
    }

    private static bool Known(QuestState state, QuestKey key) =>
        state.Finished.Contains(key) || state.Active.Exists(t => t.Key == key);

    private Dictionary<QuestKey, TaskAcceptInfo> Pending(GameplayState state)
    {
        var result = new Dictionary<QuestKey, TaskAcceptInfo>();
        foreach (var (key, offer) in _config.Offers)
        {
            if (Known(state.Quests, key) || !Satisfied(state, offer.UnlockConditionID)) continue;
            var info = new TaskAcceptInfo { TaskType = key.Type, TaskId = key.Id };
            info.FinishedCondIds.Add(offer.AcceptConditionIDList.Where(id => Satisfied(state, id)));
            result.Add(key, info);
        }
        return result;
    }

    public SC_Task_Accept_Info_Rsp PendingList(GameplayContext ctx, CS_Task_Accept_Info_Req req)
    {
        var response = new SC_Task_Accept_Info_Rsp();
        response.TaskAcceptInfos.Add(Pending(ctx.State).Values);
        return response;
    }

    private void OfferChanges(GameplayContext ctx, Dictionary<QuestKey, TaskAcceptInfo> before)
    {
        var after = Pending(ctx.State);
        var unlocked = new SC_Task_Accept_Info_Ntf { Type = Kind.Unlock };
        var updated = new SC_Task_Accept_Info_Ntf { Type = Kind.CondUpdate };
        var accepted = new SC_Task_Accept_Info_Ntf { Type = Kind.AcceptSuccess };
        foreach (var (key, info) in after)
        {
            if (!before.TryGetValue(key, out var old)) unlocked.TaskAcceptInfos.Add(info);
            else if (!old.Equals(info)) updated.TaskAcceptInfos.Add(info);
        }
        foreach (var key in before.Keys.Except(after.Keys)) accepted.RemovedTaskInfos.Add(key.ToMessage());
        foreach (var change in new[] { unlocked, updated, accepted })
            if (change.TaskAcceptInfos.Count + change.RemovedTaskInfos.Count != 0)
                ctx.Notify(Cmd.ScTaskAcceptInfoNtf, change);
    }

    private void StartNew(GameplayContext ctx, QuestKey key)
    {
        var state = ctx.State.Quests;
        if (Known(state, key)) return;
        var task = Start(ctx.State, key);
        if (_config.Offers.TryGetValue(key, out var offer))
            foreach (var id in offer.AcceptConditionIDList)
                if (_config.Conditions.TryGetValue(id, out var cond) &&
                    _config.ConditionTypes[cond.ConditionType].NeedReset != 0)
                    state.Conditions.Remove(id);
        Push(ctx, task, Update.EtaskActionUpdateTypeNew);
    }

    public bool TryStartQuest(GameplayContext ctx, QuestKey key)
    {
        if (key.Id == 0 || Known(ctx.State.Quests, key)) return false;
        try { _config.Task(key); } catch (RuleViolation) { return false; }
        StartNew(ctx, key);
        Resolve(ctx);
        return true;
    }

    public SC_Task_Accept_Rsp Accept(GameplayContext ctx, CS_Task_Accept_Req req)
    {
        var key = new QuestKey(req.TaskType, req.TaskId);
        _config.Task(key);
        var state = ctx.State.Quests;
        if (state.Finished.Contains(key)) throw new RuleViolation(Code.EnmTextTaskIsFinished);
        if (Known(state, key)) throw new RuleViolation(Code.EnmTextTaskIsProcessing);
        var before = Pending(ctx.State);
        if (!before.TryGetValue(key, out var info) ||
            info.FinishedCondIds.Count != _config.Offers[key].AcceptConditionIDList.Count)
            throw new RuleViolation(Code.EnmTextTaskAcceptFailed);
        StartNew(ctx, key);
        Resolve(ctx);
        OfferChanges(ctx, before);
        return new() { TaskType = key.Type, TaskId = key.Id };
    }

    public SC_Task_Accept_Cond_Update_Rsp Report(GameplayContext ctx, CS_Task_Accept_Cond_Update_Req req)
    {
        var id = req.CondId;
        if (!_config.Conditions.TryGetValue(id, out var cond))
            throw new RuleViolation(Code.EnmTextTaskAcceptCondNotFound);
        if (_config.ConditionTypes[cond.ConditionType].ClientReport != 1)
            throw new RuleViolation(Code.EnmTextTaskAcceptCondNotClientType);
        var before = Pending(ctx.State);
        var linked = _config.Offers.Where(pair => pair.Value.AcceptConditionIDList.Contains(id))
            .Select(pair => pair.Key).ToArray();
        if (linked.Length != 0 && linked.All(key => Known(ctx.State.Quests, key)))
            throw new RuleViolation(Code.EnmTextTaskAcceptCondAllTasksAccepted);
        if (!linked.Any(before.ContainsKey)) throw new RuleViolation(Code.EnmTextTaskAcceptCondNotInUnlockedTask);
        ctx.State.Quests.Conditions.Add(id);
        // A shared condition can make several offers ready. Evaluate them before consuming reset flags.
        var ready = linked.Where(key => before.ContainsKey(key) &&
            _config.Offers[key].AcceptConditionIDList.All(c => Satisfied(ctx.State, c))).ToArray();
        foreach (var key in ready) StartNew(ctx, key);
        Resolve(ctx);
        OfferChanges(ctx, before);
        return new() { CondId = id };
    }
}
