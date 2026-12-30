using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.Systems;
using Code = Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;
using Update = Pb.Network.EnmTaskActionUpdateType;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    public SC_Task_ActionUpdate Advance(GameplayContext ctx, CS_Task_ActionUpdate req)
    {
        var state = ctx.State.Quests;
        if (!_config.HasAction(req.TaskType, req.ActionId)) throw new RuleViolation(Code.EnmTextActionIdNotFound);
        foreach (var task in state.Active.Where(t => t.Key.Type == req.TaskType))
        {
            var step = _config.Step(task);
            var action = step.Actions.Concat(step.Fail).FirstOrDefault(a => a.Id == req.ActionId);
            if (action == null) continue;
            if (!task.Activated) throw new RuleViolation(Code.EnmTextTaskNotActivated);
            // Server-only targets (no client target, or NeverFinish) require a real game event.
            // cli=1002 + srv=46 (map-enter transition) is rejected with 1203 (EnmTextActionIdNotFound) by official.
            if ((action.Client == 1002 && action.Server == 46) || (action.Client == 35 && action.Server == 53))
                throw new RuleViolation(Code.EnmTextActionIdNotFound);
            if (action.Client is 0 or 2 || action.Server is 3 or 4 or 6 or 18 or 20 or 23 or 26 or 28 or 31 or 41 or 42 or 44 or 49 or 52)
                throw new RuleViolation(Code.EnmTextActionNotProcessing);
            // In task actions MapID names the world, not the full map instance template.
            // Sub-worlds 103..106 are streamed seamlessly inside BigWorld 100 without CS_Enter_Map.
            if (action.World != 0 && ctx.Map?.WorldId != action.World &&
                !(ctx.Map?.WorldId == 100 && action.World is >= 103 and <= 106))
                throw new RuleViolation(Code.EnmTextActionNotProcessing);
            var prior = task.Actions.GetValueOrDefault(action.Id);
            if (req.Progress == 0 || req.Progress < prior || req.Progress > action.Max)
                throw new RuleViolation("invalid_progress");
            if (req.Progress != prior)
            {
                var before = Pending(ctx.State);
                if (step.Fail.Contains(action)) Fail(ctx, task, step);
                else Record(ctx, task, step, action, req.Progress);
                Resolve(ctx);
                OfferChanges(ctx, before);
            }
            else ctx.SessionOnly = true;
            return new() { ActionId = action.Id, TaskType = task.Key.Type, Progress = req.Progress, MaxProgress = action.Max };
        }
        // Client pipelines optional + necessary / fail / server-auto-completed actions in the same tick;
        // acknowledge trailing reports from an already-passed step of an active quest, or optional/server-auto
        // actions on a finished quest, without failing with 1202.
        if (_config.TryGetActionOwner(req.TaskType, req.ActionId, out var ownerKey, out var ownerStepIdx, out var ownerAction, out var isFail))
        {
            if ((ownerAction.Client == 1002 && ownerAction.Server == 46) ||
                (ownerAction.Client == 35 && ownerAction.Server == 53))
                throw new RuleViolation(Code.EnmTextActionIdNotFound);
            var isServerAuto = ownerAction.Server is 3 or 6 or 15 or 18 or 20 or 26 or 28 or 31 or 41 or 42 or 44 or 53;
            var passedOnActive = (!ownerAction.Necessary || isFail || (!ownerAction.ServerSave && isServerAuto)) &&
                                 state.Active.Find(t => t.Key == ownerKey) is { Activated: true } activeOwner &&
                                 Array.IndexOf(_config.Task(ownerKey).Steps, activeOwner.Step) > ownerStepIdx;
            var autoOnFinished = (!ownerAction.Necessary || isFail || isServerAuto) &&
                                 state.Finished.Contains(ownerKey);
            if (passedOnActive || autoOnFinished)
            {
                ctx.SessionOnly = true;
                return new()
                {
                    ActionId = ownerAction.Id,
                    TaskType = req.TaskType,
                    Progress = Math.Clamp(req.Progress, 1u, ownerAction.Max),
                    MaxProgress = ownerAction.Max
                };
            }
        }
        throw new RuleViolation(Code.EnmTextActionNotProcessing);
    }

    public void NotifyExternalEvent(GameplayContext ctx)
    {
        var before = Pending(ctx.State);
        Resolve(ctx);
        OfferChanges(ctx, before);
    }

    public void MapEntered(GameplayContext ctx)
    {
        var before = Pending(ctx.State);
        Resolve(ctx, entered: true);
        if (RollbackUnsavedSteps(ctx, crossWorldPoiOnly: true))
            Resolve(ctx);
        OfferChanges(ctx, before);
    }

    public SC_Res_Affinity_Rollback_Task RollbackAffinityTasks(GameplayContext ctx)
    {
        var before = Pending(ctx.State);
        if (RollbackUnsavedSteps(ctx, crossWorldPoiOnly: false))
            Resolve(ctx);
        OfferChanges(ctx, before);
        return new SC_Res_Affinity_Rollback_Task { Result = 0 };
    }

    private bool RollbackUnsavedSteps(GameplayContext ctx, bool crossWorldPoiOnly)
    {
        var changed = false;
        var curWorld = ctx.Map?.WorldId ?? 0;
        foreach (var task in ctx.State.Quests.Active.ToArray())
        {
            if (!task.Activated) continue;
            if (crossWorldPoiOnly && task.Key.Type != 2) continue;
            var step = _config.Step(task);
            if (step.HasServerSave) continue;
            if (crossWorldPoiOnly &&
                !step.Actions.Any(a => a.World != 0 && a.World != curWorld &&
                                       !(curWorld == 100 && a.World is >= 103 and <= 106)))
                continue;
            var targetStep = _config.SavepointStep(task.Key, task.Step);
            if (targetStep == task.Step) continue;
            var def = _config.Task(task.Key);
            task.Step = targetStep;
            task.Actions.Clear();
            ApplyStepTime(ctx.State, task);
            task.Variables = new(task.Checkpoints.GetValueOrDefault(task.Step, def.Defaults));
            ctx.ClearedQuestVariables.Add(task.Key);
            Push(ctx, task, Update.EtaskActionUpdateTypeFail);
            changed = true;
        }
        return changed;
    }

    private bool ServerReady(GameplayContext ctx, QuestAction action, bool entered)
    {
        var map = ctx.Map?.Id;
        return action.Server switch
        {
            3 => ctx.Count(action.Argument) >= action.Max ||
                 (action.Max == 1 && tables.TryGet<P_ItemTable>(action.Argument, out var item) && item.UseType == 6 &&
                  ctx.State.Characters.Owned.Values.Any(c => item.Param.Contains(c.CharacterId))),
            4 => ulong.TryParse(action.Param, out var id) && map == id,
            6 => ctx.State.TeamLevel >= action.Argument,
            18 => CaseStageReady(ctx, action.Argument),
            20 => ctx.State.Quests.Finished.Contains(new(action.Second, action.Argument)),
            23 => entered && ctx.Map?.WorldId == action.Argument,
            28 => ulong.TryParse(action.Param, out var dungeonId28) &&
                  ctx.State.DungeonPassCounts.GetValueOrDefault(dungeonId28) >= action.Max,
            31 or 44 => true,
            41 => ctx.State.Letters.TryGetValue(action.Argument, out var letter) &&
                  letter.State == (int)EnmLetterState.Replied &&
                  (action.Second == 0 || letter.OptionId == action.Second),
            42 => ctx.State.Characters.Owned.Values.FirstOrDefault(c => c.CharacterId == action.Argument) is { } ch42 &&
                  ctx.State.Affinities.TryGetValue(ch42.InstId, out var aff42) &&
                  (aff42.TotalGiftCount > 0 || aff42.Level > 1 || aff42.Exp > 0),
            46 => entered && ulong.TryParse(action.Param, out var id46) && map == id46,
            49 => Known(ctx.State.Quests, new(action.Second, action.Argument)),
            53 => ctx.State.Characters.Owned.Values.FirstOrDefault(c => c.CharacterId == action.Argument) is { } ch53 &&
                  ctx.State.Affinities.TryGetValue(ch53.InstId, out var aff53) &&
                  aff53.TotalGiftCount >= Math.Max(1u, action.Second),
            _ => false
        };
    }

    // Resolve chains one step at a time so the client observes each transition. Check completed
    // dependencies before map-failure branches when returning from a sub-quest.
    private void Resolve(GameplayContext ctx, bool entered = false)
    {
        var state = ctx.State.Quests;
        for (var round = 0; round < 256; round++)
        {
            var changed = false;
            foreach (var task in state.Active.ToArray())
            {
                if (!task.Activated) continue;
                var step = _config.Step(task);
                var action = step.Actions.FirstOrDefault(a => task.Actions.GetValueOrDefault(a.Id) < a.Max && ServerReady(ctx, a, entered));
                if (action == null) continue;
                Record(ctx, task, step, action, action.Max);
                changed = true;
            }
            foreach (var (key, offer) in _config.Offers)
            {
                if (Known(state, key) || !Satisfied(ctx.State, offer.UnlockConditionID) ||
                    !offer.AcceptConditionIDList.All(id => Satisfied(ctx.State, id)))
                    continue;
                StartNew(ctx, key);
                changed = true;
            }
            if (changed) continue;
            if (entered)
                foreach (var task in state.Active.ToArray())
                {
                    var step = _config.Step(task);
                    if (task.Activated && step.Fail.Any(a => ServerReady(ctx, a, true))) Fail(ctx, task, step);
                }
            return;
        }
        throw new RuleViolation(Code.EnmTextTaskStepFailed);
    }

    private void Record(GameplayContext ctx, QuestProgress task, QuestStep step, QuestAction action, uint progress)
    {
        task.Actions[action.Id] = progress;
        if (progress == action.Max) ApplyAction(ctx, task.Key, action);
        // With no necessary actions the first completed alternative closes the step.
        if (progress < action.Max || step.Actions.Any(a => a.Necessary && task.Actions.GetValueOrDefault(a.Id) < a.Max))
        {
            Push(ctx, task, Update.EtaskActionUpdateTypeNormal);
            return;
        }
        foreach (var post in step.Post) ApplyAction(ctx, task.Key, post);
        var def = _config.Task(task.Key);
        var index = Array.IndexOf(def.Steps, task.Step);
        if (index < 0) throw new RuleViolation(Code.EnmTextStepIdInvalid);
        var completedStep = task.Step;
        if (index + 1 < def.Steps.Length)
        {
            task.Step = def.Steps[index + 1];
            task.Actions.Clear();
            ApplyStepTime(ctx.State, task);
            if (_config.RollbackTarget(task))
            {
                task.Checkpoints[task.Step] = new(task.Variables);
                if (task.Checkpoints.Count > (int)EnmSizeLimit.MaxTaskVarSnapshotLen)
                    task.Checkpoints.Remove(task.Checkpoints.Keys.First());
            }
            Push(ctx, task, Update.EtaskActionUpdateTypeNormal);
            OnStepOrQuestCompleted?.Invoke(ctx, task.Key, completedStep, false);
            return;
        }

        var state = ctx.State.Quests;
        if (!state.Finished.Add(task.Key)) throw new RuleViolation(Code.EnmTextTaskIsFinished);
        Remove(ctx, task, clearTrack: false);
        Reward(ctx, def);
        Push(ctx, task, Update.EtaskActionUpdateTypeFinish);
        OnStepOrQuestCompleted?.Invoke(ctx, task.Key, completedStep, true);
        foreach (var id in def.Next) StartNew(ctx, new(task.Key.Type, id));
    }

    private static void Remove(GameplayContext ctx, QuestProgress task, bool clearTrack = false)
    {
        var state = ctx.State.Quests;
        state.Active.Remove(task);
        ReleaseTime(ctx.State, task.Key);
        if (clearTrack)
            foreach (var (world, key) in state.Tracked.ToArray())
                if (key == task.Key) state.Tracked.Remove(world);
        ctx.ClearedQuestVariables.Add(task.Key);
    }

    private void Fail(GameplayContext ctx, QuestProgress task, QuestStep step)
    {
        foreach (var post in step.PostFail) ApplyAction(ctx, task.Key, post);
        if (step.Rollback == 0)
        {
            Remove(ctx, task, clearTrack: true);
            Push(ctx, task, Update.EtaskActionUpdateTypeRemoved);
            return;
        }
        var def = _config.Task(task.Key);
        if (!def.Steps.Contains(step.Rollback)) throw new RuleViolation(Code.EnmTextStepIdInvalid);
        task.Step = step.Rollback;
        task.Actions.Clear();
        ApplyStepTime(ctx.State, task);
        task.Variables = new(task.Checkpoints.GetValueOrDefault(task.Step, def.Defaults));
        ctx.ClearedQuestVariables.Add(task.Key);
        Push(ctx, task, Update.EtaskActionUpdateTypeFail);
    }

    private void ApplyAction(GameplayContext ctx, QuestKey key, QuestAction action)
    {
        if (action.Server is 7 or 8 or 34)
        {
            ApplyCaseAction(ctx, action);
            return;
        }
        if (action.Server == 31)
        {
            SetQuestSavepoint(ctx, action);
            return;
        }
        if (action.Server == 44)
        {
            ctx.State.ReturnPoint = World.ReturnPoint.Parse(action.Param, action.Param2, action.Param3);
            return;
        }
        if (action.Server == 15)
        {
            StartNew(ctx, new(action.Second == 0 ? key.Type : action.Second, action.Argument));
            return;
        }
        if (action.Server is not (1 or 2)) return;
        var settled = ctx.State.Quests.SettledActions;
        if (!settled.TryGetValue(key.Type, out var ids)) settled[key.Type] = ids = [];
        if (!ids.Add(action.Id)) return;
        foreach (var text in action.Param.Split('|'))
        {
            var (id, amount) = Item(text, '#');
            if (action.Server == 1) Grant(ctx, id, amount, EnmItemReason.EnmItemChangeTaskActionAdd);
            else ctx.Change(id, -amount, (int)EnmItemReason.EnmItemChangeTaskActionCost);
        }
    }

    private void Grant(GameplayContext ctx, uint id, long amount, EnmItemReason reason)
    {
        if (!characters.UnlockItem(ctx, id, amount, reason) && !motives.TryGrant(ctx, id, amount, reason))
            ctx.Change(id, amount, (int)reason);
    }

    private static (uint Id, long Amount) Item(string text, char separator)
    {
        var parts = text.Split(separator);
        if (parts.Length != 2 || !uint.TryParse(parts[0], out var id) ||
            !uint.TryParse(parts[1], out var amount) || amount == 0)
            throw new RuleViolation(Code.EnmTextTaskStepFailed);
        return (id, amount);
    }

    private void Reward(GameplayContext ctx, QuestDefinition task)
    {
        var state = ctx.State;
        var before = state.Levels();
        List<(uint ItemId, uint Count)>? poiShown = task.Key.Type == 2 ? [] : null;
        if (task.Reward != 0)
        {
            if (!tables.TryGet<P_DropTable_System>(task.Reward, out var drop) ||
                drop.SubDrops.Count != 0 || drop.DropGroupID.Count != 0 || drop.FixedDrop.Count == 0)
                throw new RuleViolation(Code.EnmTextTaskStepFailed);
            foreach (var item in drop.FixedDrop)
            {
                var (id, amount) = Item(item.ToStringUtf8(), '=');
                if (id == 770004) state.TeamExp = checked(state.TeamExp + (uint)amount);
                else
                {
                    Grant(ctx, id, amount, task.Key.Type == 2
                        ? EnmItemReason.EnmItemChangePoiTask : EnmItemReason.EnmItemChangeTask);
                    poiShown?.Add((id, checked((uint)amount)));
                }
            }
        }
        while (tables.TryGet<P_TeamLevelTable>(state.TeamLevel, out var level))
        {
            if (tables.TryGet<P_WorldLevelTable>(state.WorldLevel + 1, out var next) &&
                state.TeamLevel >= next.RequireTeamLevel && state.Quests.Finished.Contains(new(1, next.RequestTaskId)))
                state.WorldLevel++;
            if (state.TeamLevel >= tables.Get<P_WorldLevelTable>(state.WorldLevel).MaxTeamLevel ||
                level.RequireTeamExp == 0 || state.TeamExp < level.RequireTeamExp)
            {
                if (level.MaximumExp != 0) state.TeamExp = Math.Min(state.TeamExp, level.MaximumExp);
                break;
            }
            state.TeamExp -= level.RequireTeamExp;
            state.TeamLevel++;
        }
        if (!before.Equals(state.Levels()))
            ctx.Notify(Cmd.ScPlayerLevelDataNtf, new SC_Player_Level_Data_Ntf { BeforeList = before, UpdateList = state.Levels() });
        if (poiShown is { Count: > 0 })
            DropService.PushAwardShow(ctx, poiShown, EnmItemReason.EnmItemChangePoiTask);
    }
}
