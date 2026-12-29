using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    private static async Task CheckQuestJourney(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        var tables = resources.Tables;
        var starting = store.LoadGameplay(checked((long)role)).View.Inventory;
        long Initial(uint item) => starting.GetValueOrDefault(item);

        Task<SC_Task_ActionUpdate> Report(ulong action) =>
            client.Request(10303, new CS_Task_ActionUpdate { TaskType = 1, ActionId = action, Progress = 1 },
                10304, SC_Task_ActionUpdate.Parser);

        async Task<TaskData> Progress(uint quest, ulong step, Update kind = Update.EtaskActionUpdateTypeNormal)
        {
            var update = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            var data = update.UpdatedData;
            var current = data.CurrentStep ?? throw new InvalidOperationException($"Missing step for {quest}");
            Check(update.UpdateType == kind && data.TaskType == 1 && data.TaskId == quest &&
                data.IsActivated && current.StepId == step,
                $"Expected {kind} for {quest}/{step}, received {update}");
            var expected = tables.Get<P_TaskSteps_QuestMain>(step).Actions;
            Check(current.Actions.Select(a => a.ActionId).SequenceEqual(expected) &&
                current.Actions.All(a => a.MaxProgress == 1), $"Incomplete action list for {quest}/{step}");
            return data;
        }

        async Task NewQuest(uint id) =>
            await Progress(id, tables.Get<P_TasksList_QuestMain>(id).Steps[0], Update.EtaskActionUpdateTypeNew);

        async Task EnterMap(ulong map, EnmBornPosType expectedBorn)
        {
            await client.Enter(role, map, expectedBorn);
            var entered = await client.Finish(role, map);
            Check(entered.Result == 0 && entered.MapId == map && entered.RoleId == role, $"Could not enter {map}");
        }

        async Task Reward(uint quest)
        {
            // Both system drops grant 800 XP, 50 of currency 3, 40000 coins and two stacks of five.
            var count = quest == 10001 ? 1 : 2;
            var bag = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
            Check(bag.Reason == EnmItemReason.EnmItemChangeTask && bag.Items.Count == 2 &&
                bag.Items.Any(i => i.ItemId == 11201003 && i.ItemNum == Initial(i.ItemId) + 5 * count) &&
                bag.Items.Any(i => i.ItemId == 12240001 && i.ItemNum == Initial(i.ItemId) + 5 * count),
                $"Incorrect item rewards for {quest}");
            var money = new[]
            {
                await client.Read(10404, SC_Money_Update.Parser),
                await client.Read(10404, SC_Money_Update.Parser)
            };
            Check(money.All(m => m.Result == 0) &&
                money.Any(m => m.Type == 3 && m.Amount == Initial(770002) + 50 * count) &&
                money.Any(m => m.Type == 1 && m.Amount == Initial(1) + 40000 * count),
                $"Incorrect currency rewards for {quest}");
            var level = await client.Read(10117, SC_Player_Level_Data_Ntf.Parser);
            Check(level.Result == 0 && (count == 1
                ? level is { BeforeList: { TeamLevel: 1, TeamExp: 0 }, UpdateList: { TeamLevel: 3, TeamExp: 275 } }
                : level is { BeforeList: { TeamLevel: 3, TeamExp: 275 }, UpdateList: { TeamLevel: 6, TeamExp: 100 } }),
                $"Incorrect experience for {quest}: {level}");
        }

        Check((await Report(100010700)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "The airship trigger must wait for map entry");
        await EnterMap(205001001001, EnmBornPosType.EnmBornDefaultPos);
        await Progress(10001, 1000110);
        Check((await client.Request(10322, new CS_Task_Track_Req
            { WorldMapId = 205, Task = new TaskIdType { TaskType = 1, TaskId = 10001 } },
            10323, SC_Task_Track_Rsp.Parser)).Result == 0, "Could not track prologue 10001 on world 205");

        foreach (var quest in new uint[] { 10001, 11001 })
        {
            var definition = tables.Get<P_TasksList_QuestMain>(quest);
            var steps = definition.Steps;
            // Follow the authored order. Step IDs are not sequential and optional actions can arrive late.
            for (var i = quest == 10001 ? 1 : 0; i < steps.Count; i++)
            {
                var step = tables.Get<P_TaskSteps_QuestMain>(steps[i]);
                var actions = step.Actions.Where(id => tables.Get<P_TaskActions_QuestMain>(id).Necessary).ToArray();
                if (actions.Length == 0) actions = [step.Actions[0]];
                foreach (var id in actions)
                {
                    var ack = await Report(id);
                    Check(ack is { Result: 0, TaskType: 1, Progress: 1, MaxProgress: 1 } && ack.ActionId == id,
                        $"Quest {quest}/{step.ID} rejected action {id}: {ack}");
                    if (id == 110010600) await NewQuest(11000);
                    if (id == 1100100100)
                    {
                        var grant = await client.Read(10107, SC_Character_Newcomer_Ntf.Parser);
                        var icons = await client.Read(23916, SC_Profile_Head_Icon_Unlock_Ntf.Parser);
                        var stats = await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
                        var award = await client.Read(10206, SC_Precious_Award_Show_Ntf.Parser);
                        Check(grant.Newcomer is { CharacterId: 1006, Level: 1 } &&
                            icons.UnlockedHeadIconList.Single() == 22210007 &&
                            stats.Data.InstId == grant.Newcomer.InstId &&
                            stats.Data.AttribData.Any(a => a.AttribType == 101 && a.TotalBase == 6912000) &&
                            award.Source == EnmItemReason.EnmItemChangeTaskActionAdd &&
                            award.Items.Single() is { ItemId: 11041006, IsNew: true },
                            "Missing character, portrait, attributes or precious award popup");
                    }
                    if (id != actions[^1])
                    {
                        var partialStep = await Progress(quest, step.ID);
                        Check(partialStep.CurrentStep.Actions.Any(a => a.ActionId == id && a.Progress == 1),
                            $"Lost partial progress for action {id}");
                    }
                    else if (i + 1 < steps.Count)
                        await Progress(quest, steps[i + 1]);
                    else
                    {
                        await Reward(quest);
                        await Progress(quest, step.ID, Update.EtaskActionUpdateTypeFinish);
                        foreach (var next in definition.NextTasks) await NewQuest(next);
                        if (quest == 11001) await NewQuest(22125);
                        var unlock = await client.Read(10315, SC_Task_Accept_Info_Ntf.Parser);
                        var expected = tables.Rows<P_TaskAcceptTable>()
                            .Where(t => t.UnlockConditionID == (quest == 10001 ? 500000 : 500006) && t.AcceptConditionIDList.Count > 0)
                            .Select(t => t.TaskID).Order();
                        Check(unlock.Type == ETaskAcceptInfoNtfType.Unlock &&
                            unlock.TaskAcceptInfos.Select(t => t.TaskId).Order().SequenceEqual(expected),
                            $"Incorrect offers after {quest}");
                        Check((await Report(id)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
                            $"Expected an inactive action on replay of completed quest {quest}");
                    }
                }
            }
            if (quest == 10001)
            {
                var tracked = await client.Request(10320, new CS_Task_Track_Data_Req(),
                    10321, SC_Task_Track_Data_Rsp.Parser);
                Check(tracked.Tracked.Any(t => t.WorldMapId == 205 && t.Task is { TaskType: 1, TaskId: 10001 }),
                    "Finished prologue quest 10001 was removed from tracked map");
                var cancelPrologue = new CS_Task_Cancel_Track_Req
                    { WorldMapId = 205, Task = new TaskIdType { TaskType = 1, TaskId = 10001 } };
                for (var attempt = 0; attempt < 3; attempt++)
                    Check((await client.Request(10324, cancelPrologue, 10325, SC_Task_Cancel_Track_Rsp.Parser)).Result == 0,
                        $"Duplicate cancel #{attempt + 1} for finished 10001 returned error");
            }
            if (quest == 11001)
            {
                Check(client.FeatureUpdates.Any(u => u.UnlockFeatureList.Any(f => f.FeatureId == 4)),
                    "Feature 4 (Partner/Team) did not unlock at 11001001");
                Check(client.FeatureUpdates.Any(u => u.UnlockFeatureList.Any(f => f.FeatureId == 55)),
                    "Feature 55 (Big Map) did not unlock when 11001 finished");
            }
            await EnterMap(quest == 10001 ? 211001001001UL : 100001001001UL, EnmBornPosType.EnmBornSavePoint);
        }

        var poi = new CS_Task_ActionUpdate { TaskType = 2, ActionId = 10010100, Progress = 2 };
        Check((await client.Request(10303, poi, 10304, SC_Task_ActionUpdate.Parser)).Result != 0,
            "Out-of-range quest progress");
        poi.Progress = 1;
        Check((await client.Request(10303, poi, 10304, SC_Task_ActionUpdate.Parser)) is { Result: 0, MaxProgress: 1 } &&
              (await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser)) is
                  { UpdatedData.TaskId: 1001, UpdateType: Update.EtaskActionUpdateTypeFinish } &&
              (await client.Request(10303, poi, 10304, SC_Task_ActionUpdate.Parser)).Result == 1202,
            "POI completion or replay handling failed");
        var list = await client.Request(10300, new CS_Task_List(), 10301, SC_Task_List.Parser);
        Check(list.Result == 0 && list.TaskData.ProcessingTasks.Any(t =>
                t.TaskType == 1 && t.TaskId == 11002 && t.CurrentStep.StepId == 11002001) &&
            list.TaskData.FinishedTasks.Count(t => t.TaskType == 1 && t.TaskId is 10001 or 11001) == 2 &&
            list.TaskData.FinishedTasks.Any(t => t.TaskType == 2 && t.TaskId == 1001), "Invalid quest snapshot after replay");
        var (view, state) = store.LoadGameplay(checked((long)role));
        Check(state is { TeamLevel: 6, TeamExp: 100 } && state.Quests.Tracked.Values.Any(k => k is { Type: 1, Id: 99980 }) &&
            view.Inventory[1] == Initial(1) + 80000 && view.Inventory[770002] == Initial(770002) + 100 &&
            view.Inventory[11201003] == Initial(11201003) + 10 && view.Inventory[12240001] == Initial(12240001) + 10 &&
            !view.Inventory.ContainsKey(11041006) && state.Characters.Owned.Values.Count(c => c.CharacterId == 1006) == 1 &&
            state.Characters.UnlockedHeadIcons.Contains(22210007), "Quest replay changed persisted rewards or unrelated tracking");
    }
}
