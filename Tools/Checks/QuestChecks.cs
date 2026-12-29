using Pb.Network;

internal static partial class NetworkChecks
{
    private static async Task CheckQuests(Client client, PlayerTaskData entry)
    {
        var list = await client.Request(10300, new CS_Task_List(), 10301, SC_Task_List.Parser);
        Check(list.Result == 0 && entry.Equals(list.TaskData) && entry.ProcessingTasks.Count == 4 &&
              entry.ProcessingTasks.Any(t => t.TaskType == 1 && t.TaskId == 10001 && t.CurrentStep.StepId == 1000107),
            "Initial tasks differ between entry and reconnect");
        var poi = new TaskIdType { TaskType = 2, TaskId = 1001 };
        var main = new TaskIdType { TaskType = 1, TaskId = 99980 };
        Check((await client.Request(10307, new CS_Task_Activate_Req { TaskType = 1, TaskId = 99980 },
            10308, SC_Task_Activate_Rsp.Parser)).Result == (int)EnmTextCode.EnmTextTaskCannotActivate,
            "An automatically activated task accepted manual activation");
        Task<SC_Task_Track_Rsp> Track(TaskIdType key) => client.Request(10322,
            new CS_Task_Track_Req { WorldMapId = WorldMap, Task = key }, 10323, SC_Task_Track_Rsp.Parser);
        var cancel = new CS_Task_Cancel_Track_Req { WorldMapId = WorldMap, Task = poi };
        Check((await Track(poi)).Result == 0 && (await Track(main)).Result == 0 &&
            (await client.Request(10324, cancel, 10325, SC_Task_Cancel_Track_Rsp.Parser)).Result == 1223,
            "Stale cancellation cleared a different task");
        cancel.Task = main;
        Check((await client.Request(10324, cancel, 10325, SC_Task_Cancel_Track_Rsp.Parser)).Result == 0 &&
              (await client.Request(10324, cancel, 10325, SC_Task_Cancel_Track_Rsp.Parser)).Result == 0 &&
              (await Track(main)).Result == 0, "Could not cancel idempotently and restore tracking");
        var action = new CS_Task_ActionUpdate { TaskType = 2, ActionId = 10010100, Progress = 1 };
        Check((await client.Request(10303, action, 10304, SC_Task_ActionUpdate.Parser)).Result == 1202,
            "A POI for world 100 progressed in the starting scene");
        var variable = new CS_Task_LocalVar_Update_Req
            { TaskType = 1, TaskId = 99980, VarId = 33, Value = long.MinValue, Persist = true };
        Check((await client.Request(10328, variable, 10329, SC_Task_LocalVar_Update_Rsp.Parser)).Result == 0,
            "Saving a signed quest variable failed");
        variable.Persist = false;
        variable.Value = 17;
        await client.Request(10328, variable, 10329, SC_Task_LocalVar_Update_Rsp.Parser);
        var batch = await client.Request(10318, new CS_Task_Get_Req { Task = { main, poi, new TaskIdType() } },
            10319, SC_Task_Get_Rsp.Parser);
        Check(batch.Tasks[0].Task.LocalVariables.Single().Value == 17 && !batch.Tasks[1].Finished &&
              batch.Tasks[1].Task.CurrentStep.Actions.Single().Progress == 0 && batch.Tasks[2].Result == 1201,
              "Batch lookup lost an overlay, POI progress or per-task error");
        var locked = new CS_Task_Accept_Req { TaskType = 1, TaskId = 31109 };
        Check((await client.Request(10311, locked, 10312, SC_Task_Accept_Rsp.Parser)).Result == 1216 &&
              (await client.Request(10316, new CS_Task_Accept_Cond_Update_Req { CondId = 500006 },
                  10317, SC_Task_Accept_Cond_Update_Rsp.Parser)).Result == 1218 &&
              (await client.Request(10316, new CS_Task_Accept_Cond_Update_Req { CondId = 300001 },
                  10317, SC_Task_Accept_Cond_Update_Rsp.Parser)).Result == 1219, "Bypassed quest prerequisites");
    }

    private static async Task CheckQuestTime(Client client)
    {
        const ulong world = 100001001001;
        var task = new TaskIdType { TaskType = 1, TaskId = 11002 };
        Check((await client.Request(10322, new CS_Task_Track_Req { Task = task, WorldMapId = world },
            10323, SC_Task_Track_Rsp.Parser)).Result == 0, "Tracking a quest in a second world failed");
        Task<SC_GameTime_Setup_Res> Set(CS_GameTime_Setup_Req req) =>
            client.Request(20012, req, 20013, SC_GameTime_Setup_Res.Parser);
        var setup = new CS_GameTime_Setup_Req
            { SlipToTime = 1140, Weather = 3, Lock = EnmGameTimeLockReason.TrackedTask };
        Check((await Set(setup)).Result == 1225, "Quest locked time outside the configured interval");
        setup.SlipToTime = 1020;
        setup.Weather = 1;
        Check((await Set(setup)).Result == 1229, "Quest accepted the wrong weather");
        setup.Weather = 3;
        Check((await Set(setup)) is { Result: 0, HasLock: true } &&
              (await Set(new CS_GameTime_Setup_Req { SlipToTime = 1080 })).Result == 1228 &&
              (await client.Request(20014, new CS_GameTime_Align_Req(), 20015, SC_GameTime_Align_Rsp.Parser))
                  is { CurTime: 1020, CurWeather: 3 }, "Time lock was not enforced");
        setup.Unlock = EnmGameTimeLockReason.TrackedTask;
        Check((await Set(setup)) is { Result: 0, HasUnlock: true } &&
              (await client.Request(10324, new CS_Task_Cancel_Track_Req { Task = task, WorldMapId = world },
                  10325, SC_Task_Cancel_Track_Rsp.Parser)).Result == 0, "Time lock was not released");
    }

    private static async Task CheckOffers(Client client)
    {
        var offer = new CS_Task_Accept_Req { TaskType = 1, TaskId = 31109 };
        Check((await client.Request(10311, offer, 10312, SC_Task_Accept_Rsp.Parser)).Result == 1216,
            "Unlocked task bypassed its remaining condition");
        var cond = new CS_Task_Accept_Cond_Update_Req { CondId = 300001 };
        Check((await client.Request(10316, cond, 10317, SC_Task_Accept_Cond_Update_Rsp.Parser)).Result == 0,
            "Unlocked condition was rejected");
        async Task Accepted(uint task)
        {
            var added = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            var removed = await client.Read(10315, SC_Task_Accept_Info_Ntf.Parser);
            Check(added.UpdatedData.TaskId == task && added.UpdateType == EnmTaskActionUpdateType.EtaskActionUpdateTypeNew &&
                  removed.Type == ETaskAcceptInfoNtfType.AcceptSuccess && removed.RemovedTaskInfos.Single().TaskId == task,
                $"Offer {task} did not transition to active");
        }
        await Accepted(31109);
        Check((await client.Request(10316, cond, 10317, SC_Task_Accept_Cond_Update_Rsp.Parser)).Result == 1220,
            "Condition reused after acceptance");
        offer.TaskId = 22125;
        Check((await client.Request(10311, offer, 10312, SC_Task_Accept_Rsp.Parser)).Result ==
              (int)EnmTextCode.EnmTextTaskIsProcessing,
            "Auto-accepted quest 22125 was not already active");
    }

    private static async Task VerifyQuests(Client client, SC_Fin_Enter_Map entry)
    {
        var list = await client.Request(10300, new CS_Task_List(), 10301, SC_Task_List.Parser);
        var tracked = await client.Request(10320, new CS_Task_Track_Data_Req(), 10321, SC_Task_Track_Data_Rsp.Parser);
        var offers = await client.Request(10313, new CS_Task_Accept_Info_Req(), 10314, SC_Task_Accept_Info_Rsp.Parser);
        Check(entry.TaskData.Equals(list.TaskData) && entry.RoleInfo.BaseInfo.LevelData is { TeamLevel: 10, TeamExp: 50 } &&
              list.TaskData.ProcessingTasks.Single(t => t.TaskId == 99980).LocalVariables.Single().Value == long.MinValue &&
              list.TaskData.ProcessingTasks.Any(t => t.TaskId == 31109) &&
              list.TaskData.ProcessingTasks.Any(t => t.TaskId == 22125) &&
              list.TaskData.FinishedTasks.Any(t => t.TaskId == 10001) &&
              list.TaskData.FinishedTasks.Any(t => t.TaskId == 11002) &&
              list.TaskData.FinishedTasks.Any(t => t.TaskId == 11003) &&
              list.TaskData.ProcessingTasks.Any(t => t.TaskId == 99988) &&
              tracked.Tracked.Single() is { WorldMapId: WorldMap, Task.TaskId: 99980 } &&
              offers.TaskAcceptInfos.Any(t => t.TaskId == 31031) &&
              offers.TaskAcceptInfos.All(t => t.TaskId is not (31109 or 22125)),
            "Restart lost a quest, saved session-only data or changed an offer");
    }
}
