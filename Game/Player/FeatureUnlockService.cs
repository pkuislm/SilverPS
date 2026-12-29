using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Quests;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Player;

public sealed record UnlockSnapshot(HashSet<uint> Features, HashSet<uint> Conditions);

public sealed class FeatureUnlockService
{
    private sealed record Clause(int SubType, string[] Args, ulong NeedCount);
    private sealed record FeatureDef(uint Id, Clause[] Clauses);
    private sealed record FinishEventDef(uint Id, Clause Clause);
    private sealed record ConditionDef(uint Id, uint[] FinishEvents);

    private readonly Dictionary<ulong, List<(uint TaskId, int Index)>> _mainStepOrder = [];
    private readonly Dictionary<(uint TaskId, ulong StepId), int> _taskStepIndex = [];
    private readonly List<FeatureDef> _features = [];
    private readonly Dictionary<uint, FinishEventDef> _finishEvents = [];
    private readonly List<ConditionDef> _conditions = [];

    public FeatureUnlockService(ITableManager tables)
    {
        if (tables.TryGet("P_TasksList_QuestMain", out _))
        {
            foreach (var task in tables.Rows<P_TasksList_QuestMain>())
            {
                for (var i = 0; i < task.Steps.Count; i++)
                {
                    var stepId = task.Steps[i];
                    _taskStepIndex[(task.ID, stepId)] = i;
                    if (!_mainStepOrder.TryGetValue(stepId, out var owners))
                        _mainStepOrder[stepId] = owners = [];
                    owners.Add((task.ID, i));
                }
            }
        }

        if (tables.TryGet("P_UnlockFeatureTable", out _))
        {
            foreach (var row in tables.Rows<P_UnlockFeatureTable>())
            {
                var clauses = new List<Clause>(3);
                if (row.SubType1 != 0)
                    clauses.Add(new Clause(row.SubType1, ToStrings(row.Args1), row.NeedCount1));
                if (row.SubType2 != 0)
                    clauses.Add(new Clause(row.SubType2, ToStrings(row.Args2), row.NeedCount2));
                if (row.SubType3 != 0)
                    clauses.Add(new Clause(row.SubType3, ToStrings(row.Args3), row.NeedCount3));
                _features.Add(new FeatureDef(row.ID, clauses.ToArray()));
            }
        }

        if (tables.TryGet("P_GlobalEventFinish_Unlock", out _))
        {
            foreach (var row in tables.Rows<P_GlobalEventFinish_Unlock>())
                _finishEvents[row.ID] = new FinishEventDef(
                    row.ID,
                    new Clause(row.SubType, ToStrings(row.Args), row.NeedCount));
        }

        if (tables.TryGet("P_UnlockConditionTable", out _))
        {
            foreach (var row in tables.Rows<P_UnlockConditionTable>())
                _conditions.Add(new ConditionDef(row.ID, row.FinishEvents.ToArray()));
        }
    }

    private static string[] ToStrings(IReadOnlyList<ByteString> values)
    {
        if (values.Count == 0) return [];
        var result = new string[values.Count];
        for (var i = 0; i < values.Count; i++)
            result[i] = values[i].ToStringUtf8();
        return result;
    }

    private int GetStepIndex(uint taskId, ulong stepId) =>
        _taskStepIndex.GetValueOrDefault((taskId, stepId), -1);

    private bool IsMainStepCompleted(GameplayState state, ulong stepId)
    {
        if (!_mainStepOrder.TryGetValue(stepId, out var owners)) return false;
        foreach (var (taskId, idx) in owners)
        {
            var key = new QuestKey(1, taskId);
            if (state.Quests.Finished.Contains(key)) return true;
            if (state.Quests.Active.Any(t => t.Key == key && GetStepIndex(taskId, t.Step) > idx))
                return true;
        }
        return false;
    }

    private bool IsMainStepReached(GameplayState state, ulong stepId)
    {
        if (!_mainStepOrder.TryGetValue(stepId, out var owners)) return false;
        foreach (var (taskId, idx) in owners)
        {
            var key = new QuestKey(1, taskId);
            if (state.Quests.Finished.Contains(key)) return true;
            if (state.Quests.Active.Any(t => t.Key == key && t.Activated && GetStepIndex(taskId, t.Step) >= idx))
                return true;
        }
        return false;
    }

    private bool Satisfies(GameplayState state, Clause clause)
    {
        var args = clause.Args;
        var need = clause.NeedCount;
        return clause.SubType switch
        {
            0 => true,
            1 => args.Length > 0 && uint.TryParse(args[0], out var lv) &&
                 (ulong)state.Characters.Owned.Values.Count(c => c.Level >= lv) >= Math.Max(1UL, need),
            2 => (ulong)state.Characters.Owned.Count >= Math.Max(1UL, need),
            3 => need <= 1,
            4 => args.Length > 0 && uint.TryParse(args[0], out var tid) &&
                 state.Quests.Finished.Contains(new(1, tid)),
            5 => args.Length > 0 && ulong.TryParse(args[0], out var sid) &&
                 IsMainStepCompleted(state, sid),
            6 => args.Length > 0 && uint.TryParse(args[0], out var tlv) &&
                 state.TeamLevel >= tlv,
            15 => args.Length > 0 &&
                  (state.TriggeredProgressEvents.Contains($"15:{args[0]}") ||
                   (uint.TryParse(args[0], out var poi) && state.Quests.Finished.Contains(new(2, poi)))),
            28 => args.Length > 0 && uint.TryParse(args[0], out var rg) &&
                  state.CompletedRookieGuides.Contains(rg),
            79 => args.Length > 0 && ulong.TryParse(args[0], out var rsid) &&
                  IsMainStepReached(state, rsid),
            129 => args.Length > 0 && uint.TryParse(args[0], out var gg) &&
                   state.ReadGuides.Contains(gg),
            161 => args.Length > 0 &&
                   (state.TriggeredProgressEvents.Contains($"161:{args[0]}") ||
                    (uint.TryParse(args[0], out var rg2) && state.CompletedRookieGuides.Contains(rg2))),
            _ => args.Length > 0 && state.TriggeredProgressEvents.Contains($"{clause.SubType}:{args[0]}")
        };
    }

    public HashSet<uint> EvaluateFeatures(GameplayState state)
    {
        var result = new HashSet<uint>(state.UnlockedFeatures);
        result.UnionWith(state.PlayedUnlockAnimations);
        foreach (var feature in _features)
        {
            var unlocked = true;
            for (var i = 0; i < feature.Clauses.Length; i++)
            {
                if (!Satisfies(state, feature.Clauses[i]))
                {
                    unlocked = false;
                    break;
                }
            }
            if (unlocked) result.Add(feature.Id);
        }
        return result;
    }

    public HashSet<uint> EvaluateConditions(GameplayState state)
    {
        var result = new HashSet<uint>();
        foreach (var condition in _conditions)
        {
            if (condition.FinishEvents.Length == 0) continue;
            var unlocked = true;
            for (var i = 0; i < condition.FinishEvents.Length; i++)
            {
                if (!_finishEvents.TryGetValue(condition.FinishEvents[i], out var ev) ||
                    !Satisfies(state, ev.Clause))
                {
                    unlocked = false;
                    break;
                }
            }
            if (unlocked) result.Add(condition.Id);
        }
        return result;
    }

    public UnlockSnapshot Capture(GameplayState state) => new(EvaluateFeatures(state), EvaluateConditions(state));

    public SC_Unlock_Data_Get BuildUnlockData(GameplayState state)
    {
        var features = EvaluateFeatures(state);
        var conditions = EvaluateConditions(state);
        state.UnlockedFeatures.UnionWith(features);
        var rsp = new SC_Unlock_Data_Get();
        foreach (var cid in conditions.Order())
            rsp.UnlockConditionList.Add(cid);
        foreach (var fid in features.Order())
            rsp.UnlockFeatureList.Add(new UnlockFeatureData
            {
                FeatureId = fid,
                IsRead = state.PlayedUnlockAnimations.Contains(fid)
            });
        return rsp;
    }

    public void AppendChanges(GameplayState state, UnlockSnapshot before, List<(Cmd Id, IMessage Body)> notifications)
    {
        var afterFeatures = EvaluateFeatures(state);
        var afterConditions = EvaluateConditions(state);
        state.UnlockedFeatures.UnionWith(afterFeatures);

        if (afterConditions.Any(id => !before.Conditions.Contains(id)))
        {
            var condNtf = new SC_Unlock_Condition_Update_Ntf();
            foreach (var cid in afterConditions.Order())
                condNtf.UnlockConditionList.Add(cid);
            notifications.Add((Cmd.ScUnlockConditionUpdateNtf, condNtf));
        }

        var newFeatures = afterFeatures.Where(id => !before.Features.Contains(id)).Order().ToArray();
        if (newFeatures.Length > 0)
        {
            var featNtf = new SC_Unlock_Feature_Update_Ntf();
            foreach (var fid in newFeatures)
                featNtf.UnlockFeatureList.Add(new UnlockFeatureData
                {
                    FeatureId = fid,
                    IsRead = state.PlayedUnlockAnimations.Contains(fid)
                });
            notifications.Add((Cmd.ScUnlockFeatureUpdateNtf, featNtf));
        }
    }
}
