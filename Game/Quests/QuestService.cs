using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using Code = Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;
using Update = Pb.Network.EnmTaskActionUpdateType;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService(ITableManager tables, TimeProvider clock, CharacterService characters,
    MotiveService motives)
{
    private readonly QuestCatalog _config = new(tables);
    private readonly S_PlayerIniTable _initial = tables.Get<S_PlayerIniTable>(1);
    private readonly HashSet<ulong> _trackableWorlds = BuildTrackableWorlds(tables);
    internal Action<GameplayContext, QuestKey, ulong, bool>? OnStepOrQuestCompleted { get; set; }
    internal Action<GameplayContext, ulong>? OnSavepointUnlockedOrSynced { get; set; }

    private static HashSet<ulong> BuildTrackableWorlds(ITableManager tables)
    {
        var worlds = new HashSet<ulong>();
        foreach (var map in tables.Rows<P_MapDataTable>())
        {
            if (map.BClientOnly != 0) continue;
            worlds.Add(map.ID);
            if (map.WorldID != 0) worlds.Add(map.WorldID);
        }
        if (tables.TryGet("C_WorldData", out var worldTable))
            foreach (var row in worldTable.Rows)
                if (row.TryGet<ulong>("ID", out var id) && id != 0)
                    worlds.Add(id);
        return worlds;
    }

    public void Initialize(GameplayState state)
    {
        state.GameMinutes = Minute(_initial.Tod.ToStringUtf8());
        state.Weather = _initial.Weather;
        foreach (var id in _initial.Task) Start(state, new(1, id));
        foreach (var id in _initial.POITask) Start(state, new(2, id));
    }

    private QuestProgress Start(GameplayState state, QuestKey key)
    {
        var def = _config.Task(key);
        if (def.Steps.Length == 0) throw new RuleViolation(Code.EnmTextTaskNoStep);
        if (state.Quests.Active.Count >= (int)EnmSizeLimit.MaxProcessingTasksLen) throw new RuleViolation("busy");
        var task = new QuestProgress
        {
            Key = key, Step = def.Steps[0], Activated = def.Activated, Variables = new(def.Defaults)
        };
        state.Quests.Active.Add(task);
        if (task.Activated) ApplyStepTime(state, task);
        return task;
    }

    private QuestProgress Require(QuestState state, QuestKey key)
    {
        _config.Task(key);
        if (state.Finished.Contains(key)) throw new RuleViolation(Code.EnmTextTaskIsFinished);
        return state.Active.Find(t => t.Key == key) ?? throw new RuleViolation(Code.EnmTextTaskNotProcessing);
    }

    private static TaskData Identity(QuestKey key) => new() { TaskType = key.Type, TaskId = key.Id };

    private TaskData Data(GameplayContext ctx, QuestProgress task)
    {
        var data = Identity(task.Key);
        data.IsActivated = task.Activated;
        data.CurrentStep = new TaskStep { StepId = task.Step };
        foreach (var action in _config.Step(task).Actions)
            data.CurrentStep.Actions.Add(new Pb.Network.TaskAction
            {
                ActionId = action.Id, Progress = task.Actions.GetValueOrDefault(action.Id), MaxProgress = action.Max
            });
        var vars = new Dictionary<uint, long>(task.Variables);
        if (!ctx.ClearedQuestVariables.Contains(task.Key) &&
            ctx.Player.QuestSession.Variables.TryGetValue(task.Key, out var local))
            foreach (var (id, value) in local) vars[id] = value;
        foreach (var (id, value) in vars) data.LocalVariables.Add(new LocalVariable { VarId = id, Value = value });
        return data;
    }

    public PlayerTaskData Snapshot(GameplayContext ctx)
    {
        var result = new PlayerTaskData();
        result.ProcessingTasks.Add(ctx.State.Quests.Active.Select(task => Data(ctx, task)));
        result.FinishedTasks.Add(ctx.State.Quests.Finished.Select(Identity));
        return result;
    }

    private void Push(GameplayContext ctx, QuestProgress task, Update type) =>
        ctx.Notify(Cmd.ScNtfTaskProgressUpdate, new SC_Task_ProgressUpdate_Ntf
        {
            UpdatedData = Data(ctx, task), UpdateType = type
        });

    private static void CheckBatch(int count)
    {
        if (count > (int)EnmSizeLimit.MaxProcessingTasksLen)
            throw new RuleViolation(Code.EnmTextTaskReqRepeatedSizeOverLimit);
    }

    public SC_Task_Get_Rsp Get(GameplayContext ctx, CS_Task_Get_Req req)
    {
        CheckBatch(req.Task.Count);
        var result = new SC_Task_Get_Rsp();
        foreach (var id in req.Task)
        {
            var key = QuestKey.From(id);
            var entry = new TaskOneData { Task = Identity(key) };
            if (ctx.State.Quests.Finished.Contains(key)) entry.Finished = true;
            else
            {
                try { entry.Task = Data(ctx, Require(ctx.State.Quests, key)); }
                catch (RuleViolation e) when (e.ProtocolCode is int code) { entry.Result = code; }
            }
            result.Tasks.Add(entry);
        }
        return result;
    }

    public SC_Task_Activate_Rsp Activate(GameplayContext ctx, CS_Task_Activate_Req req)
    {
        var task = Require(ctx.State.Quests, new(req.TaskType, req.TaskId));
        if (_config.Task(task.Key).Activated) throw new RuleViolation(Code.EnmTextTaskCannotActivate);
        if (task.Activated) throw new RuleViolation(Code.EnmTextTaskAlreadyActivated);
        var before = Pending(ctx.State);
        task.Activated = true;
        ApplyStepTime(ctx.State, task);
        Push(ctx, task, Update.EtaskActionUpdateTypeActivate);
        Resolve(ctx);
        OfferChanges(ctx, before);
        return new() { TaskType = req.TaskType, TaskId = req.TaskId };
    }

    public SC_Task_Reset_Rsp Reset(GameplayContext ctx, CS_Task_Reset_Req req)
    {
        CheckBatch(req.Tasks.Count);
        var response = new SC_Task_Reset_Rsp();
        var before = Pending(ctx.State);
        var reset = new HashSet<QuestKey>();
        foreach (var id in req.Tasks)
        {
            var entry = new TaskResetResult { Task = id };
            response.Results.Add(entry);
            try
            {
                var task = Require(ctx.State.Quests, QuestKey.From(id));
                var def = _config.Task(task.Key);
                if (!def.Resettable) throw new RuleViolation(Code.EnmTextTaskCannotReset);
                if (!reset.Add(task.Key)) continue;
                task.Step = def.Steps[0];
                task.Actions.Clear();
                task.Checkpoints.Clear();
                task.Activated = def.Activated;
                task.Variables = new(def.Defaults);
                ReleaseTime(ctx.State, task.Key);
                if (task.Activated) ApplyStepTime(ctx.State, task);
                ctx.ClearedQuestVariables.Add(task.Key);
                Push(ctx, task, Update.EtaskActionUpdateTypeReset);
            }
            catch (RuleViolation e) when (e.ProtocolCode is int code) { entry.Result = code; }
        }
        if (reset.Count == 0) ctx.SessionOnly = true;
        else
        {
            Resolve(ctx);
            OfferChanges(ctx, before);
        }
        return response;
    }

    public SC_Task_LocalVar_Update_Rsp SetVariable(GameplayContext ctx, CS_Task_LocalVar_Update_Req req)
    {
        var task = Require(ctx.State.Quests, new(req.TaskType, req.TaskId));
        var session = ctx.Player.QuestSession.Variables;
        var local = session.GetValueOrDefault(task.Key);
        if (req.VarId == 0) throw new RuleViolation("invalid_variable");
        if (task.Variables.Keys.Union(local?.Keys.AsEnumerable() ?? []).Append(req.VarId).Distinct().Count()
            > (int)EnmSizeLimit.MaxTaskLocalVariableLen)
            throw new RuleViolation(Code.EnmTextTaskReqRepeatedSizeOverLimit);
        if (req.Persist)
        {
            task.Variables[req.VarId] = req.Value;
            ctx.AfterCommit(() => local?.Remove(req.VarId));
        }
        else
        {
            ctx.SessionOnly = true;
            ctx.AfterCommit(() =>
            {
                if (local == null) session[task.Key] = local = [];
                local[req.VarId] = req.Value;
            });
        }
        return new() { TaskType = req.TaskType, TaskId = req.TaskId, VarId = req.VarId, Value = req.Value };
    }

    public SC_Task_Track_Data_Rsp Tracked(GameplayContext ctx, CS_Task_Track_Data_Req req)
    {
        var result = new SC_Task_Track_Data_Rsp();
        foreach (var (world, key) in ctx.State.Quests.Tracked)
            result.Tracked.Add(new TaskTrackData { WorldMapId = world, Task = key.ToMessage() });
        return result;
    }

    public SC_Task_Track_Rsp Track(GameplayContext ctx, CS_Task_Track_Req req)
    {
        var state = ctx.State.Quests;
        var task = Require(state, QuestKey.From(req.Task));
        if (!task.Activated) throw new RuleViolation(Code.EnmTextTaskNotActivated);
        if (!_trackableWorlds.Contains(req.WorldMapId))
            throw new RuleViolation("missing_map");
        if (!state.Tracked.ContainsKey(req.WorldMapId) && state.Tracked.Count >= (int)EnmSizeLimit.MaxTrackedTasksLen)
            throw new RuleViolation(Code.EnmTextTaskReqRepeatedSizeOverLimit);
        if (state.Tracked.TryGetValue(req.WorldMapId, out var prior) && prior != task.Key)
            ReleaseTime(ctx.State, prior);
        state.Tracked[req.WorldMapId] = task.Key;
        return new() { Task = req.Task, WorldMapId = req.WorldMapId };
    }

    public SC_Task_Cancel_Track_Rsp CancelTrack(GameplayContext ctx, CS_Task_Cancel_Track_Req req)
    {
        var tracked = ctx.State.Quests.Tracked;
        if (!tracked.TryGetValue(req.WorldMapId, out var key))
        {
            ctx.SessionOnly = true;
            return new() { Task = req.Task, WorldMapId = req.WorldMapId };
        }
        if (key != QuestKey.From(req.Task))
            throw new RuleViolation(Code.EnmTextTaskTrackNotTracked);
        tracked.Remove(req.WorldMapId);
        ReleaseTime(ctx.State, key);
        return new() { Task = req.Task, WorldMapId = req.WorldMapId };
    }
}
