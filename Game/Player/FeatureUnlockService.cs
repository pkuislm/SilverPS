using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Systems;
using SilverPalace.Game.World;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;
using Google.Protobuf;

namespace SilverPalace.Game.Player;

public sealed record UnlockSnapshot(HashSet<uint> Features, HashSet<uint> Conditions);

public sealed class FeatureUnlockService
{
    private sealed record Clause(int SubType, string[] Args, ulong NeedCount);
    private sealed record FeatureDef(uint Id, Clause[] Clauses);
    private sealed record FinishEventDef(uint Id, Clause Clause);
    private sealed record ConditionDef(uint Id, uint[] FinishEvents);

    private readonly GlobalEventEvaluator _evaluator;
    private readonly RegionProgressService? _regions;
    private readonly List<FeatureDef> _features = [];
    private readonly Dictionary<uint, FinishEventDef> _finishEvents = [];
    private readonly List<ConditionDef> _conditions = [];

    public GlobalEventEvaluator Evaluator => _evaluator;

    public FeatureUnlockService(ITableManager tables, GlobalEventEvaluator? evaluator = null,
        RegionProgressService? regions = null)
    {
        _evaluator = evaluator ?? new GlobalEventEvaluator(tables);
        _regions = regions;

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

    private bool Satisfies(GameplayState state, Clause clause) =>
        _evaluator.Evaluate(state, _regions, clause.SubType, clause.Args, clause.NeedCount, isUnlockClause: true).Satisfied;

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

    public UnlockSnapshot Capture(GameplayState state)
    {
        // Always evaluate features before conditions so SubType=58 (GES_UnlockFeature) sees newly unlocked features.
        var features = EvaluateFeatures(state);
        state.UnlockedFeatures.UnionWith(features);
        var conditions = EvaluateConditions(state);
        return new(features, conditions);
    }

    public SC_Unlock_Data_Get BuildUnlockData(GameplayState state)
    {
        var features = EvaluateFeatures(state);
        state.UnlockedFeatures.UnionWith(features);
        var conditions = EvaluateConditions(state);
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
        state.UnlockedFeatures.UnionWith(afterFeatures);
        var afterConditions = EvaluateConditions(state);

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
