using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    // The next main quests require team level 16. Earn the missing experience through ordinary
    // exploration reports in world 100, starting with the POI quest supplied to a new player.
    private static async Task CheckExploration(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        const ulong world = 100001001001;
        await client.Enter(role, world);
        var entry = await client.Finish(role, world);
        Check(entry.TaskData.ProcessingTasks.Any(t => t.TaskId == 99988 && t.CurrentStep.StepId == 9998801) &&
            entry.TaskData.ProcessingTasks.Any(t => t.TaskType == 2 && t.TaskId == 9006),
            "Missing exploration or team level quest");
        var reports = new Stack<uint>();
        reports.Push(9006);
        var seen = new HashSet<uint>();
        var finished = new HashSet<uint>();
        var unlocked = new List<uint>();
        var poiAwardShows = 0;
        var level = entry.RoleInfo.BaseInfo.LevelData;
        void Notification(CSMsgPkg packet)
        {
            switch (packet.Head.Cmd)
            {
                case 10117:
                    var change = SC_Player_Level_Data_Ntf.Parser.ParseFrom(packet.Body);
                    Check(change.BeforeList.Equals(level), "Skipped a team EXP update");
                    level = change.UpdateList;
                    break;
                case 10302:
                    var update = SC_Task_ProgressUpdate_Ntf.Parser.ParseFrom(packet.Body);
                    var task = update.UpdatedData;
                    if (task.TaskType == 2 && update.UpdateType == Update.EtaskActionUpdateTypeFinish)
                        Check(finished.Add(task.TaskId), $"Duplicate completion for POI {task.TaskId}");
                    if (task.TaskType == 1 && update.UpdateType == Update.EtaskActionUpdateTypeNew)
                    {
                        Check(level.TeamLevel >= 16, "The next chapter opened before team level 16");
                        unlocked.Add(task.TaskId);
                    }
                    break;
                case 10217:
                    var award = SC_Award_Show_Ntf.Parser.ParseFrom(packet.Body);
                    if (award.Source == EnmItemReason.EnmItemChangePoiTask && award.Items.Count > 0)
                        poiAwardShows++;
                    break;
                case 10212 or 10404 or 10315 or 20007 or 10912 or 10913 or 20104 or 21204 or 21205 or 20016 or 10852 or 20454 or 23002: break;
                default: throw new InvalidOperationException($"Unexpected POI notification {packet.Head.Cmd}");
            }
        }
        var tables = resources.Tables;
        while (level.TeamLevel < 16 && reports.TryPop(out var id))
        {
            if (!seen.Add(id)) continue;
            var quest = tables.Get<P_TasksList_POIQuest>(id);
            var steps = quest.Steps.Select(s => tables.Get<P_TaskSteps_POIQuest>(s)).ToArray();
            var actions = steps.Select(s => s.Actions.Select(a => tables.Get<P_TaskActions_POIQuest>(a)).ToArray()).ToArray();
            if (steps.Any(s => s.PostId.Count != 0) || actions.SelectMany(a => a).Any(a =>
                a.MapID != 100 || a.ServerTargetType != 0 || a.TargetType is 0 or 2)) continue;
            foreach (var step in actions)
            {
                var required = step.Where(a => a.Necessary).ToArray();
                if (required.Length == 0) required = [step.First()];
                foreach (var action in required)
                {
                    var reply = await client.Request(10303, new CS_Task_ActionUpdate
                        { ActionId = action.ID, TaskType = 2, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser, Notification);
                    Check(reply.Result == 0 && reply.ActionId == action.ID, $"POI {id} action failed: {reply}");
                }
            }
            var result = await client.Request(10318, new CS_Task_Get_Req
                { Task = { new TaskIdType { TaskId = id, TaskType = 2 } } }, 10319, SC_Task_Get_Rsp.Parser, Notification);
            Check(result.Tasks.Single().Finished && finished.Contains(id), $"Missing POI completion for {id}");
            foreach (var next in quest.NextTasks) reports.Push(next);
        }
        var state = store.LoadGameplay((long)role).State!;
        Check(level.TeamLevel == 16 && level.Equals(state.Levels()) && state.Quests.Finished.Contains(new(1, 99988)) &&
            unlocked.SequenceEqual(new uint[] { 11004, 11009 }) && state.Weather == 3 &&
            finished.All(id => state.Quests.Finished.Contains(new(2, id))) && poiAwardShows > 0,
            $"Exploration did not clear the level gate or push award popups: {level}, {finished.Count} POIs, {poiAwardShows} awards");
        Console.WriteLine($"PASS  {finished.Count} exploration quests, team level 16, main quests 11004 and 11009");
    }
}
