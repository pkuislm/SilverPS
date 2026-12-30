using Pb.Network;
using Pb.Resource;
using SilverPalace.Resource;
using Code = Pb.Network.EnmTextCode;

namespace SilverPalace.Game.Quests;

internal sealed record QuestDefinition(QuestKey Key, ulong[] Steps, uint[] Next, uint Reward,
    bool Activated, bool Resettable, Dictionary<uint, long> Defaults);
internal sealed record QuestStep(ulong Id, QuestAction[] Actions, QuestAction[] Fail,
    QuestAction[] Post, QuestAction[] PostFail, ulong Rollback, IReadOnlyList<string> Time, int Weather)
{
    public bool HasServerSave => Actions.Any(static a => a.ServerSave);
}
internal sealed record QuestAction(ulong Id, bool Necessary, uint Client, uint Server, bool ServerSave, ulong World,
    string Param, string Param2, string Param3)
{
    public uint Argument => uint.TryParse(Param, out var value) ? value : 0;
    public uint Second => uint.TryParse(Param2, out var value) ? value : 0;
    public uint Max => Server is 3 or 28 && Second > 0 ? Second : 1;
}

// Normalize the four typed table families. The unsuffixed (legacy) tables have a different schema.
internal sealed class QuestCatalog
{
    private readonly Dictionary<QuestKey, QuestDefinition> _tasks = [];
    private readonly Dictionary<(uint, ulong), QuestStep> _steps = [];
    private readonly Dictionary<(uint Type, ulong ActionId), (QuestKey Task, int StepIndex, QuestAction Action, bool IsFail)> _actionOwners = [];
    private readonly HashSet<(uint, ulong)> _actions = [];
    private readonly HashSet<(uint, ulong)> _rollbackTargets = [];
    internal Dictionary<QuestKey, P_TaskAcceptTable> Offers { get; }
    internal Dictionary<uint, P_TaskAcceptCond> Conditions { get; }
    internal Dictionary<int, P_TaskAcceptCondType> ConditionTypes { get; }

    internal QuestCatalog(ITableManager tables)
    {
        Offers = tables.Rows<P_TaskAcceptTable>().ToDictionary(r => new QuestKey((uint)r.TaskType, r.TaskID));
        Conditions = tables.Rows<P_TaskAcceptCond>().ToDictionary(r => r.ID);
        ConditionTypes = tables.Rows<P_TaskAcceptCondType>().ToDictionary(r => r.ConditionType);
        foreach (var suffix in new[] { "QuestMain", "POIQuest", "Wanted", "DailyTask" })
        {
            var actions = tables.Rows("P_TaskActions_" + suffix).ToDictionary(r => r.Get<ulong>("ID"), r =>
                new QuestAction(r.Get<ulong>("ID"), r.GetOrDefault("necessary", false),
                    r.GetOrDefault("target_type", 0u), r.GetOrDefault("server_target_type", 0u),
                    r.GetOrDefault("server_save", false),
                    r.GetOrDefault("MapID", 0UL),
                    r.Has("server_param1") ? r.GetText("server_param1") : "",
                    r.Has("server_param2") ? r.GetText("server_param2") : "",
                    r.Has("server_param3") ? r.GetText("server_param3") : ""));
            foreach (var row in tables.Rows("P_TaskSteps_" + suffix))
            {
                var type = (uint)row.Get<int>("TaskType");
                var id = row.Get<ulong>("ID");
                // The step's action lists are authoritative. Two POI actions have stale origin_step.
                QuestAction[] Read(string field) => row.GetList<ulong>(field).Select(k => actions[k]).ToArray();
                var step = new QuestStep(id, Read("actions"), Read("fail_action"), Read("post_id"),
                    Read("post_failaction"), row.GetOrDefault("rollback_step_when_fail", 0UL),
                    row.GetTextList("push_game_time"), row.GetOrDefault("set_game_weather", 0));
                _steps.Add((type, id), step);
                if (step.Rollback != 0) _rollbackTargets.Add((type, step.Rollback));
                foreach (var action in step.Actions.Concat(step.Fail)) _actions.Add((type, action.Id));
            }
            foreach (var row in tables.Rows("P_TasksList_" + suffix))
            {
                var key = new QuestKey((uint)row.Get<int>("TaskType"), row.Get<uint>("ID"));
                var stepIds = row.GetList<ulong>("steps").ToArray();
                _tasks.Add(key, new(key, stepIds,
                    row.GetList<uint>("next_tasks").ToArray(), row.GetOrDefault("reward_id", 0u),
                    row.GetOrDefault("ActiveState", 0u) != 0, row.GetOrDefault("Resettable", 0u) != 0, []));
                for (var i = 0; i < stepIds.Length; i++)
                {
                    if (_steps.TryGetValue((key.Type, stepIds[i]), out var step))
                    {
                        foreach (var act in step.Actions)
                            _actionOwners.TryAdd((key.Type, act.Id), (key, i, act, false));
                        foreach (var act in step.Fail)
                            _actionOwners.TryAdd((key.Type, act.Id), (key, i, act, true));
                    }
                }
            }
            foreach (var row in tables.Rows("P_TaskLocalVar_" + suffix))
            {
                var key = new QuestKey((uint)row.Get<int>("TaskType"), checked((uint)row.Get<ulong>("TaskID")));
                _tasks[key].Defaults.Add(checked((uint)row.Get<ulong>("ID")),
                    unchecked((long)row.GetOrDefault("VarValue", 0UL)));
            }
        }
    }

    public QuestDefinition Task(QuestKey key)
    {
        if (key.Id == 0 || key.Type is < 1 or > 4) throw new RuleViolation(Code.EnmTextTaskIdInvalid);
        return _tasks.GetValueOrDefault(key) ?? throw new RuleViolation(Code.EnmTextTaskIdNotFound);
    }

    public QuestStep Step(QuestProgress task) => _steps.GetValueOrDefault((task.Key.Type, task.Step))
        ?? throw new RuleViolation(Code.EnmTextStepIdNotFound);
    public bool HasAction(uint type, ulong action) => _actions.Contains((type, action));
    public bool TryGetActionOwner(uint type, ulong actionId, out QuestKey task, out int stepIndex, out QuestAction action, out bool isFail)
    {
        if (_actionOwners.TryGetValue((type, actionId), out var info))
        {
            task = info.Task;
            stepIndex = info.StepIndex;
            action = info.Action;
            isFail = info.IsFail;
            return true;
        }
        task = default;
        stepIndex = -1;
        action = null!;
        isFail = false;
        return false;
    }
    public bool RollbackTarget(QuestProgress task) => _rollbackTargets.Contains((task.Key.Type, task.Step));

    public ulong SavepointStep(QuestKey key, ulong currentStep)
    {
        var steps = Task(key).Steps;
        var idx = Array.IndexOf(steps, currentStep);
        if (idx <= 0) return steps.Length > 0 ? steps[0] : currentStep;
        for (var j = idx; j >= 0; j--)
        {
            if (j == 0) return steps[0];
            if (_steps.TryGetValue((key.Type, steps[j]), out var s) && s.HasServerSave)
                return steps[j];
        }
        return steps[0];
    }
}
