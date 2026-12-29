using System.Globalization;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using Code = Pb.Network.EnmTextCode;
using Reason = Pb.Network.EnmGameTimeLockReason;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    private const uint Day = 1440;
    private readonly ILookup<uint, P_TaskPersistentTable_QuestMain> _locks =
        tables.Rows<P_TaskPersistentTable_QuestMain>().Where(x => x.SystemType == 24)
            .ToLookup(x => checked((uint)x.TaskID));

    private static uint Minute(string time)
    {
        var parts = time.Split(':');
        return uint.Parse(parts[0], CultureInfo.InvariantCulture) * 60 +
               uint.Parse(parts[1], CultureInfo.InvariantCulture);
    }

    private P_TaskPersistentTable_QuestMain? LockFor(QuestProgress task)
    {
        if (task.Key.Type != 1) return null;
        var steps = _config.Task(task.Key).Steps;
        var current = Array.IndexOf(steps, task.Step);
        return _locks[task.Key.Id].FirstOrDefault(row =>
        {
            var start = Array.IndexOf(steps, (ulong)row.StepIDStart);
            var end = Array.IndexOf(steps, (ulong)row.StepIDEnd);
            return start >= 0 && start <= current && current < end;
        });
    }

    private static void ReleaseTime(GameplayState state, QuestKey key)
    {
        if (state.TimeLock == key) state.TimeLock = null;
    }

    private void ApplyStepTime(GameplayState state, QuestProgress task)
    {
        var step = _config.Step(task);
        if (step.Time is ["2", var time]) state.GameMinutes = Minute(time);
        if (step.Weather is > 0 and <= 4) state.Weather = (uint)step.Weather;
        if (state.TimeLock is not { } key) return;
        var tracked = state.Quests.Active.Find(t => t.Key == key);
        var window = tracked == null ? null : LockFor(tracked);
        if (window == null || CheckWindow(window, state.GameMinutes, state.Weather) != null)
            state.TimeLock = null;
    }

    private static Code? CheckWindow(P_TaskPersistentTable_QuestMain row, uint minute, uint weather)
    {
        var args = row.ObjectParam.ToStringUtf8().Split('#');
        if (minute < Minute(args[0]) || minute > Minute(args[1])) return Code.EnmTextTaskTrackTodTimeInvalid;
        if (weather != uint.Parse(args[2], CultureInfo.InvariantCulture)) return Code.EnmTextTaskTrackTodWeatherInvalid;
        return null;
    }

    private bool HasActiveTimeLock(GameplayState state)
    {
        if (state.TimeLock is not { } key) return false;
        if (!state.Quests.Tracked.ContainsValue(key))
        {
            state.TimeLock = null;
            return false;
        }
        var tracked = state.Quests.Active.Find(t => t.Key == key);
        if (tracked is not { Activated: true } || LockFor(tracked) == null)
        {
            state.TimeLock = null;
            return false;
        }
        return true;
    }

    public SC_GameTime_Setup_Res SetTime(GameplayContext ctx, CS_GameTime_Setup_Req req)
    {
        var state = ctx.State;
        if (req.HasUnlock)
        {
            if (req.Unlock != Reason.TrackedTask) throw new RuleViolation("invalid_time");
            if (state.TimeLock == null) ctx.SessionOnly = true;
            else state.TimeLock = null;
            return new SC_GameTime_Setup_Res
            {
                SlipToTime = state.GameMinutes,
                Weather = state.Weather,
                Unlock = req.Unlock
            };
        }

        var from = state.GameMinutes;
        // The PC client adds 1440 when choosing an earlier time on the following day (or up to 2*Day for locked windows).
        if (req.SlipToTime >= 2 * Day || req.Weather > 4) throw new RuleViolation("invalid_time");
        var to = req.SlipToTime < from ? req.SlipToTime + Day : req.SlipToTime;
        if (to > from + Day && !req.HasLock) throw new RuleViolation("invalid_time");
        var response = new SC_GameTime_Setup_Res { SlipToTime = to, Weather = req.Weather == 0 ? state.Weather : req.Weather };
        if (req.HasLock)
        {
            if (req.Lock != Reason.TrackedTask) throw new RuleViolation("invalid_time");
            var world = ctx.Player.Profile.WorldMapId;
            if (!state.Quests.Tracked.TryGetValue(world, out var key) &&
                (ctx.Map is not { } curMap ||
                 (!state.Quests.Tracked.TryGetValue(curMap.WorldId, out key) &&
                  !state.Quests.Tracked.TryGetValue(curMap.Id, out key))))
                throw new RuleViolation(Code.EnmTextTaskTrackNotTracked);
            if (key.Type != 1 || !_locks.Contains(key.Id)) throw new RuleViolation(Code.EnmTextTaskTrackTodConfNotFound);
            var row = LockFor(Require(state.Quests, key));
            if (row == null || row.MapID != ctx.Map?.WorldId)
                throw new RuleViolation(Code.EnmTextTaskTrackTodStepInvalid);
            if (CheckWindow(row, to % Day, response.Weather) is { } error) throw new RuleViolation(error);
            state.TimeLock = key;
            response.Lock = req.Lock;
        }
        else if (HasActiveTimeLock(state))
        {
            throw new RuleViolation(Code.EnmTextTaskTrackTodLocked);
        }

        var before = Pending(state);
        state.GameMinutes = to % Day;
        state.Weather = response.Weather;
        ctx.KnownTime = (state.GameMinutes, state.Weather); // The setup response already carries this change.
        foreach (var task in state.Quests.Active.Where(t => t.Activated).ToArray())
        {
            var step = _config.Step(task);
            var action = step.Actions.FirstOrDefault(a => a.Server == 26 &&
                (a.Argument < from ? a.Argument + Day : a.Argument) <= to);
            if (action != null) Record(ctx, task, step, action, action.Max);
        }
        Resolve(ctx);
        OfferChanges(ctx, before);
        return response;
    }
}
