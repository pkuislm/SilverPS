using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    private static async Task CheckNextChapter(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        const ulong city = 100001001001, dungeon = 213001001001, point = 12020016;
        var tables = resources.Tables;
        var player = checked((long)role);
        var (before, start) = store.LoadGameplay(player);
        var gained = new HashSet<uint>();
        Check(start is { TeamLevel: 16, GameMinutes: 720, Weather: 3 }, "Unexpected start of chapter");

        Task<SC_Task_ActionUpdate> Report(ulong action) => client.Request(10303,
            new CS_Task_ActionUpdate { TaskType = 1, ActionId = action, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser);

        async Task Progress(uint quest, ulong step, Update kind = Update.EtaskActionUpdateTypeNormal)
        {
            var update = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            Check(update.UpdateType == kind && update.UpdatedData.TaskType == 1 && update.UpdatedData.TaskId == quest &&
                update.UpdatedData.CurrentStep.StepId == step, $"Expected {kind} for {quest}/{step}, received {update}");
        }

        async Task Advance(uint quest, ulong first, ulong stop)
        {
            var steps = tables.Get<P_TasksList_QuestMain>(quest).Steps;
            var end = steps.IndexOf(stop);
            var from = steps.IndexOf(first);
            Check(from >= 0 && end > from, $"Missing segment {quest}/{first} to {stop}");
            for (var i = from; i < end; i++)
            {
                var step = tables.Get<P_TaskSteps_QuestMain>(steps[i]);
                var actions = step.Actions.Select(id => tables.Get<P_TaskActions_QuestMain>(id)).ToArray();
                var required = actions.Where(a => a.Necessary).ToArray();
                if (required.Length == 0) required = [actions.First()];
                foreach (var action in required)
                {
                    if (action.ServerTargetType != 31) // Savepoints advance on the server.
                    {
                        var ack = await Report(action.ID);
                        Check(ack.Result == 0 && ack.ActionId == action.ID && ack.Progress == 1,
                            $"Rejected {quest}/{step.ID} action {action.ID} with {ack.Result}");
                    }
                    if (action.ID == 1100900500)
                    {
                        var item = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
                        Check(item.Reason == EnmItemReason.EnmItemChangeTaskActionAdd &&
                            item.Items.Single().ItemId == 22100001 &&
                            item.Items.Single().ItemNum == before.Inventory.GetValueOrDefault(22100001u) + 1,
                            "Incorrect chapter item grant");
                    }
                    if (action.ServerTargetType == 7)
                        Check((await client.Read(10704, SC_Case_Receive_Ntf.Parser)).CaseId == 1003,
                            "Missing dungeon case");
                    if (action.ServerTargetType == 8)
                    {
                        var clue = uint.Parse(action.ServerParam1.ToStringUtf8());
                        // Both 11004055 and 11004060 grant 1003207. Only the first sends a notification.
                        if (gained.Add(clue))
                        {
                            var notice = await client.Read(10705, SC_Case_NewClue_Ntf.Parser);
                            Check(notice.ClueId == clue && notice.GainTime > 0, $"Missing clue {clue}");
                        }
                    }
                    await Progress(quest, action == required[^1] ? steps[i + 1] : step.ID);
                }
            }
        }

        async Task Deduce(ulong step, uint phase)
        {
            var objective = tables.Get<P_TaskSteps_QuestMain>(step).Actions.Single();
            Check((await Report(objective)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
                $"Case objective {objective} accepted a client report");
            var stage = tables.Get<P_CaseStageTable>(phase);
            var put = new CS_Case_Clue_Put();
            foreach (var clue in stage.ClueIDList)
            {
                Check(gained.Contains(clue), $"Missing quest grant for clue {clue}");
                put.Clues.Add(new ClueStatus { ClueId = clue });
            }
            var ack = await client.Request(10702, put, 10703, SC_Case_Clue_Put.Parser);
            Check(ack is { Result: 0, CaseId: 1003 } && ack.FinishedPhase == phase &&
                ack.Clues.Count == put.Clues.Count && ack.Clues.All(c => c.OnSlot && c.Deduced && c.ClueId == c.NodeId),
                $"Incorrect deduction for {phase}, received {ack}");
            var update = await client.Read(10709, SC_Case_Update_Ntf.Parser);
            Check(update.ProcessingCase.CaseId == 1003 && update.ProcessingCase.FinishedPhase == phase &&
                update.ReminderInfo.IsReminder == (stage.Reminder != 0) &&
                update.ReminderInfo.ReminderPhase == (stage.Reminder == 0 ? 0u : phase),
                $"Incorrect case phase or reminder after {phase}");
            await Progress(11004, step + 1);
        }

        await Advance(11009, 11009014, 11009001);
        Check((await Report(1100900100)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Skipped the 17:00 objective");
        Check((await client.Request(20012, new CS_GameTime_Setup_Req { SlipToTime = 1020 }, 20013,
            SC_GameTime_Setup_Res.Parser)) is { Result: 0, SlipToTime: 1020 }, "Could not set chapter time");
        await Progress(11009, 11009002);
        await Advance(11009, 11009002, 11009016);
        Check((await client.Read(20007, SC_GameTime_Slip_Ntf.Parser)) is { SlipToTime: 1200, CurWeather: 3 },
            "Missing 20:00 transition");
        var saved = store.LoadGameplay(player).State!;
        Check(saved.CurrentSavepoint == point && saved.UnlockedSavepoints.Contains(point),
            "Chapter did not set the return savepoint");
        await Advance(11009, 11009016, 11009009);
        Check((await Report(1100900900)).Result == (int)EnmTextCode.EnmTextActionIdNotFound,
            "Map-enter objective accepted a client report");

        await client.Enter(role, dungeon);
        var entry = await client.Finish(role, dungeon);
        Check(entry.Result == 0 && entry.MapId == dungeon &&
            entry.TaskData.ProcessingTasks.Any(t => t.TaskId == 11004 && t.CurrentStep.StepId == 11004002) &&
            entry.TaskData.ProcessingTasks.Any(t => t.TaskId == 11009 && t.CurrentStep.StepId == 11009010),
            "Dungeon entry did not advance 11004 and 11009");
        await Progress(11004, 11004002);
        await Progress(11009, 11009010);
        Check((await Report(1100901000)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Parent advanced without finishing the dungeon");
        await Advance(11004, 11004002, 11004012);
        await Deduce(11004012, 1003101);
        await Advance(11004, 11004013, 11004054);
        await Deduce(11004054, 1003102);
        await Advance(11004, 11004055, 11004057);
        await Deduce(11004057, 1003103);
        await Advance(11004, 11004058, 11004073);
        Check((await Report(1100407300)).Result == (int)EnmTextCode.EnmTextActionIdNotFound,
            "Dungeon exit accepted a client report");
        Check((await Report(1100901200)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "The city objective completed while still in the dungeon");

        var entered = await client.Request(10013, new CS_Enter_Map { RoleId = role, MapId = city },
            10014, SC_Enter_Map.Parser);
        var ready = await client.Read(10017, SC_Map_Ready_Ntf.Parser);
        var returned = await client.Finish(role, city);
        await Progress(11004, 11004073, Update.EtaskActionUpdateTypeFinish);
        await Progress(11009, 11009011);
        await Progress(80728, 80728001, Update.EtaskActionUpdateTypeNew);
        await Progress(11009, 11009012);
        var offers = await client.Read(10315, SC_Task_Accept_Info_Ntf.Parser);
        var accepted = await client.Read(10315, SC_Task_Accept_Info_Ntf.Parser);
        Check(offers.Type == ETaskAcceptInfoNtfType.Unlock && offers.TaskAcceptInfos.Any(t => t.TaskId == 80501) &&
            accepted.Type == ETaskAcceptInfoNtfType.AcceptSuccess &&
            accepted.RemovedTaskInfos.Any(t => t.TaskId == 80728),
            "Missing 11004-dependent offers or 80728 auto-accept");
        Check(entered.Result == 0 && entered.SavepointId == point && ready.BornPosType == EnmBornPosType.EnmBornSavePoint &&
            ready.SavepointId == point && ready.CurrentSavepoint == point && ready.UnlockedSavepoints.Contains(point) &&
            returned.Result == 0 && returned.MapId == city && returned.BornPosType == EnmBornPosType.EnmBornSavePoint &&
            returned.CurrentSavepoint == point && returned.UnlockedSavepoints.Contains(point),
            "Return to the city lost the chapter savepoint");
        Check((await Report(1100901200)).Result == 0, "City return objective was rejected");
        var rewards = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var money = new[] { await client.Read(10404, SC_Money_Update.Parser), await client.Read(10404, SC_Money_Update.Parser) };
        var level = await client.Read(10117, SC_Player_Level_Data_Ntf.Parser);
        Check(rewards.Reason == EnmItemReason.EnmItemChangeTask &&
            rewards.Items.Any(i => i.ItemId == 11201003 && i.ItemNum == before.Inventory[i.ItemId] + 5) &&
            rewards.Items.Any(i => i.ItemId == 12240001 && i.ItemNum == before.Inventory[i.ItemId] + 5) &&
            money.Any(m => m.Type == 3 && m.Amount == before.Inventory[770002] + 50) &&
            money.Any(m => m.Type == 1 && m.Amount == before.Inventory[1] + 40000) &&
            level.BeforeList.Equals(start!.Levels()) &&
            level.UpdateList.TeamExp + (level.UpdateList.TeamLevel - 16) * 825 == start.TeamExp + 800,
            "Incorrect settlement for 11009");
        await Progress(11009, 11009012, Update.EtaskActionUpdateTypeFinish);
        await Progress(11005, 11005001, Update.EtaskActionUpdateTypeNew);
        await Progress(91004, 91004001, Update.EtaskActionUpdateTypeNew);
        Check((await client.Read(20007, SC_GameTime_Slip_Ntf.Parser)) is { SlipToTime: 660, CurWeather: 3 },
            "The first step of 11005 did not reset the time to 11:00");
        var state = store.LoadGameplay(player).State!;
        var board = state.Quests.Cases[1003];
        Check(board.FinishedPhase == 1003103 && board.GainTimes.Count == 7 && board.Slots.Count == 7 &&
            state.Quests.Finished.Contains(new(1, 11004)) && state.Quests.Finished.Contains(new(1, 11009)) &&
            state.Quests.Active.Any(t => t.Key.Id == 11005 && t.Step == 11005001) &&
            state.GameMinutes == 660 && state.Weather == 3, "Saved chapter state diverged from notifications");
    }
}
