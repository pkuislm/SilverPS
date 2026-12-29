using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    private void SetQuestSavepoint(GameplayContext ctx, QuestAction action)
    {
        // Some tasks choose a world savepoint before leaving a quest map. The first
        // parameter, when present, names the destination rather than the current map.
        if (!ulong.TryParse(action.Param2, out var id) || MapService.SavepointMap(tables, id) is not { } map ||
            (action.Param.Length != 0 && (!ulong.TryParse(action.Param, out var target) || target != map.ID)))
            throw new RuleViolation(EnmTextCode.EnmTextTaskStepFailed);
        ctx.State.UnlockedSavepoints.Add(id);
        ctx.State.CurrentSavepoint = id;
        OnSavepointUnlockedOrSynced?.Invoke(ctx, id);
    }

    public SC_SavePoint_Unlock UnlockSavepoint(GameplayContext ctx, CS_SavePoint_Unlock req)
    {
        if (MapService.SavepointMap(tables, req.SavepointId) is not { } map)
            throw new RuleViolation("missing_map");
        if (ctx.Map is { } current && current.WorldId != map.WorldID)
            throw new RuleViolation("map_condition");
        ctx.State.UnlockedSavepoints.Add(req.SavepointId);
        OnSavepointUnlockedOrSynced?.Invoke(ctx, req.SavepointId);
        return new SC_SavePoint_Unlock { SavepointId = req.SavepointId };
    }

    public SC_SavePoint_Sync SyncSavepoint(GameplayContext ctx, CS_SavePoint_Sync req)
    {
        if (!MapService.TryGetAnyFunctionalNpc(tables, req.SavepointId, out _, out var type, out var templateId) ||
            type != 101 ||
            !tables.TryGet<P_SavePointTemplateTable>(templateId, out var template) ||
            MapService.SavepointMap(tables, req.SavepointId) is not { } map)
            throw new RuleViolation("missing_map");
        if (ctx.Map is { } current && current.WorldId != map.WorldID)
            throw new RuleViolation("map_condition");
        if (!ctx.State.UnlockedSavepoints.Contains(req.SavepointId))
        {
            if (template.BDefault) ctx.State.UnlockedSavepoints.Add(req.SavepointId);
            else throw new RuleViolation("locked_savepoint");
        }
        ctx.State.CurrentSavepoint = req.SavepointId;
        OnSavepointUnlockedOrSynced?.Invoke(ctx, req.SavepointId);
        return new SC_SavePoint_Sync { SavepointId = req.SavepointId };
    }
}
