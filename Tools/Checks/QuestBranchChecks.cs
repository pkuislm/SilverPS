using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    private static async Task CheckQuestBranch(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        const ulong archive = 212001001001;
        const ulong returnMap = 100001001001;
        var initial = store.LoadGameplay(checked((long)role)).View.Inventory;

        Task<SC_GameTime_Align_Rsp> Align() => client.Request(20014,
            new CS_GameTime_Align_Req(), 20015, SC_GameTime_Align_Rsp.Parser);

        Task<SC_Task_ActionUpdate> Report(ulong id) => client.Request(10303,
            new CS_Task_ActionUpdate { TaskType = 1, ActionId = id, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser);

        async Task Bag(params (uint Item, int Amount)[] grants)
        {
            var bag = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
            Check(bag.Reason == EnmItemReason.EnmItemChangeTaskActionAdd && bag.Items.Count == grants.Length &&
                grants.All(g => bag.Items.Any(i => i.ItemId == g.Item &&
                    i.ItemNum == initial.GetValueOrDefault(g.Item) + g.Amount)),
                $"Incorrect items for a quest action: {bag}");
        }

        async Task Progress(uint quest, ulong step, Update kind = Update.EtaskActionUpdateTypeNormal)
        {
            var update = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            Check(update.UpdateType == kind && update.UpdatedData.TaskType == 1 &&
                update.UpdatedData.TaskId == quest && update.UpdatedData.CurrentStep.StepId == step,
                $"Expected {kind} for {quest}/{step}, received {update}");
        }

        async Task AdvanceTo(uint quest, ulong first, ulong stop)
        {
            var steps = resources.Tables.Get<P_TasksList_QuestMain>(quest).Steps;
            var start = steps.IndexOf(first);
            var end = steps.IndexOf(stop);
            Check(start >= 0 && end > start, $"Missing quest segment {quest}/{first} to {stop}");
            for (var i = start; i < end; i++)
            {
                var step = resources.Tables.Get<P_TaskSteps_QuestMain>(steps[i]);
                var required = step.Actions.Where(id => resources.Tables.Get<P_TaskActions_QuestMain>(id).Necessary)
                    .ToArray();
                if (required.Length == 0) required = [step.Actions[0]];
                foreach (var id in required)
                {
                    var ack = await Report(id);
                    Check(ack is { Result: 0, TaskType: 1, Progress: 1, MaxProgress: 1 } && ack.ActionId == id,
                        $"Quest {quest}/{step.ID} rejected action {id}: {ack}");
                    switch (id)
                    {
                        case 1100200100:
                            await Bag((11201003, 1), (11401001, 3));
                            break;
                        case 1100201800:
                            var weapon = await client.Read(20166, SC_Motive_Add_Ntf.Parser);
                            Check(weapon.Reason == EnmItemReason.EnmItemChangeTaskActionAdd &&
                                weapon.MotiveElems.Single() is { MotiveId: 12031001, MotiveUniqId: > 0 },
                                "Quest action did not grant a unique weapon");
                            break;
                        case 1100205800:
                            await Bag((12240001, 1));
                            break;
                        case 1100205900:
                            await Bag((21100001, 1));
                            break;
                    }
                    await Progress(quest, id == required[^1] ? steps[i + 1] : step.ID);
                    if (id == required[^1] && steps[i + 1] == 11002031)
                        Check((await client.Read(20007, SC_GameTime_Slip_Ntf.Parser)) is
                            { SlipToTime: 1080, CurWeather: 1 }, "Missing quest time and weather notification");
                }
            }
        }

        async Task EnterChild(ulong map, ulong parentStep, uint child, ulong first, bool expectParentProgress = false)
        {
            await client.Enter(role, map);
            var entered = await client.Finish(role, map);
            Check(entered.Result == 0 && entered.MapId == map &&
                entered.TaskData.ProcessingTasks.Any(t => t.TaskId == 11002 && t.CurrentStep.StepId == parentStep) &&
                entered.TaskData.ProcessingTasks.Any(t => t.TaskId == child && t.CurrentStep.StepId == first),
                $"Map {map} should advance {child} and leave the parent waiting");
            if (expectParentProgress) await Progress(11002, parentStep);
            await Progress(child, first);
        }

        async Task ReturnFrom(uint child, ulong next, Vector3Int expected, int facing)
        {
            var entry = await client.Request(10013, new CS_Enter_Map { RoleId = role, MapId = returnMap },
                10014, SC_Enter_Map.Parser);
            Check(entry.Result == 0 && entry.MapId == returnMap, $"Could not return from {child}");
            var ready = await client.Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(ready.MapId == returnMap && ready.BornPosType == EnmBornPosType.EnmBornPosition &&
                expected.Equals(ready.LastLogoutLocation) && ready.Rotation?.Y == facing,
                $"Return from {child} lost the configured position or facing: {ready}");
            var returned = await client.Finish(role, returnMap);
            Check(returned.Result == 0 && returned.MapId == returnMap &&
                returned.BornPosType == EnmBornPosType.EnmBornPosition && expected.Equals(returned.LastLogoutLocation) &&
                returned.TaskData.FinishedTasks.Any(t => t.TaskType == 1 && t.TaskId == child) &&
                returned.TaskData.ProcessingTasks.Any(t => t.TaskId == 11002 && t.CurrentStep.StepId == next),
                $"Successful return from {child} rolled back the parent or lost the spawn point");
        }

        async Task SetVariable(uint task, uint variable, long value, bool persist)
        {
            var result = await client.Request(10328, new CS_Task_LocalVar_Update_Req
            {
                TaskType = 1, TaskId = task, VarId = variable, Value = value, Persist = persist
            }, 10329, SC_Task_LocalVar_Update_Rsp.Parser);
            Check(result.Result == 0 && result.Value == value, $"Variable update failed for {task}/{variable}");
        }

        Check((await Report(1100200100)).Result == 1202, "Quest materials granted outside the configured world");
        await client.Enter(role, returnMap);
        Check((await client.Finish(role, returnMap)).Result == 0, "Could not enter the quest world");
        await SetVariable(11002, 10010, -11, true);
        await AdvanceTo(11002, 11002001, 11002009);
        Check(client.FeatureUpdates.Any(u => u.UnlockFeatureList.Any(f => f.FeatureId == 5)),
            "Feature 5 (Character) did not unlock at 11002003");
        await SetVariable(11002, 10010, 27, true);
        await SetVariable(11002, 10010, 36, false);
        Check((await Report(1100200900)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Client bypassed the unfinished archive quest");
        // Returning to region 100 before entering the archive triggers the parent's failure branch.
        await client.Enter(role, returnMap);
        var retry = await client.Finish(role, returnMap);
        Check(retry.Result == 0 && retry.TaskData.ProcessingTasks.Any(t =>
                t.TaskId == 11002 && t.CurrentStep.StepId == 11002006 && t.CurrentStep.Actions.Single().Progress == 0 &&
                t.LocalVariables.Single(v => v.VarId == 10010).Value == -11) &&
            retry.TaskData.ProcessingTasks.Any(t => t.TaskId == 91001 && t.CurrentStep.StepId == 91001001),
            "Premature return failed to roll back the parent or advanced the child");
        await Progress(11002, 11002006, Update.EtaskActionUpdateTypeFail);
        await AdvanceTo(11002, 11002006, 11002009);
        await EnterChild(archive, 11002009, 91001, 91001002);
        await AdvanceTo(91001, 91001002, 91001009);
        // The server records the return point without a client action for step 91001009.
        await Progress(91001, 91001010);
        Check((await Report(9100101001)).Result == 0, "Archive exit was rejected");
        await Progress(91001, 91001010, Update.EtaskActionUpdateTypeFinish);
        await Progress(11002, 11002027);
        await ReturnFrom(91001, 11002027, new() { X = 150193, Y = 50491, Z = 32118 }, -118);

        await AdvanceTo(11002, 11002027, 11002034);
        Check(await Align() is { CurTime: 1080, CurWeather: 1 }, "Quest did not set the clock to 18:00");
        var unlockRes = await client.Request(20012, new CS_GameTime_Setup_Req
            { SlipToTime = 2460, Weather = 3, Unlock = EnmGameTimeLockReason.TrackedTask },
            20013, SC_GameTime_Setup_Res.Parser);
        Check(unlockRes is { Result: 0, HasUnlock: true, Unlock: EnmGameTimeLockReason.TrackedTask, SlipToTime: 1080, Weather: 1 } &&
              await Align() is { CurTime: 1080, CurWeather: 1 },
            $"Idempotent unlock after step transition failed or altered clock: {unlockRes}");
        Check((await Report(1100203400)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Client bypassed the 19:00 time requirement");
        var setup = await client.Request(20012, new CS_GameTime_Setup_Req { SlipToTime = 1140 },
            20013, SC_GameTime_Setup_Res.Parser);
        Check(setup is { Result: 0, SlipToTime: 1140 }, $"Could not advance the clock to 19:00: {setup}");
        await Progress(11002, 11002028);
        var aligned = await Align();
        Check(aligned.CurTime == 1140 && aligned.CurWeather == setup.Weather, "Time setup and alignment disagree");

        await AdvanceTo(11002, 11002028, 11002037);
        Check((await Report(1100203700)).Result == (int)EnmTextCode.EnmTextActionIdNotFound,
            "Client action 1100203700 (cli=1002, srv=46) should be rejected with 1203 like official");
        await EnterChild(207001001001, 11002038, 91003, 91003002, expectParentProgress: true);
        await SetVariable(91003, 71, 42, true);
        await SetVariable(91003, 71, 43, false);
        var child = new TaskIdType { TaskType = 1, TaskId = 91003 };
        var batch = await client.Request(10309, new CS_Task_Reset_Req
        {
            Tasks = { new TaskIdType { TaskType = 1, TaskId = 11002 }, child, child, new TaskIdType() }
        }, 10310, SC_Task_Reset_Rsp.Parser);
        Check(batch.Result == 0 && batch.Results.Select(r => r.Result).SequenceEqual([1215, 0, 0, 1201]),
            "Reset failed to isolate duplicates and per-task errors");
        await Progress(91003, 91003001, Update.EtaskActionUpdateTypeReset);
        await Progress(91003, 91003002);
        var fresh = await client.Request(10318, new CS_Task_Get_Req { Task = { child } }, 10319, SC_Task_Get_Rsp.Parser);
        Check(fresh.Tasks.Single().Task.LocalVariables.Count == 0, "Reset retained local variable overlays");
        await AdvanceTo(91003, 91003002, 91003031);
        await Progress(91003, 91003022);
        Check((await Report(9100302201)).Result == 0, "Quest 91003 exit was rejected");
        await Progress(91003, 91003022, Update.EtaskActionUpdateTypeFinish);
        await Progress(11002, 11002065);
        await ReturnFrom(91003, 11002065, new() { X = 134099, Y = 31607, Z = 33531 }, 133);

        await AdvanceTo(11002, 11002065, 11002061);
        Check((await Report(1100206101)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Client bypassed the requirement to obtain character 1004");
        await client.Enter(role, WorldMap);
        var world = await client.Finish(role, WorldMap);
        Check(world is { Result: 0, MapId: WorldMap, WorldMapId: WorldMap,
                BornPosType: EnmBornPosType.EnmBornSavePoint, LastLogoutLocation: null },
            "Quest return position leaked into the next world");
        var waiting = world.TaskData.ProcessingTasks.Single(t => t.TaskType == 1 && t.TaskId == 11002).CurrentStep;
        Check(waiting.StepId == 11002061 && waiting.Actions.Any(a => a.ActionId == 1100206101) &&
            waiting.Actions.All(a => a.Progress == 0), "Quest advanced without character 1004");
        var now = await Align();
        Check(world.RoleInfo.MapInfo.CurrentGametime == now.CurTime && world.RoleInfo.MapInfo.CurrentWeather == now.CurWeather,
            "World snapshot and time alignment disagree after the second return");
        var (view, saved) = store.LoadGameplay(checked((long)role));
        Check(saved is { ReturnPoint: null } && saved.Quests.Finished.Contains(new(1, 91001)) &&
            saved.Quests.Finished.Contains(new(1, 91003)) &&
            saved.Quests.Active.Any(t => t.Key is { Type: 1, Id: 11002 } && t.Step == 11002061) &&
            saved.Quests.Active.All(t => t.Key is not { Type: 1, Id: 91001 or 91003 }) &&
            saved.Characters.Owned.Values.All(c => c.CharacterId != 1004),
            "Stored child completion and parent progress disagree after returning to the world");
        Check(!view.Inventory.ContainsKey(12031001) &&
            view.Inventory[12240001] == initial.GetValueOrDefault(12240001u) + 1 &&
            view.Inventory[21100001] == initial.GetValueOrDefault(21100001u) + 1,
            "Quest items were lost or a weapon leaked into the ordinary inventory");
    }
}
