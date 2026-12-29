using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static async Task CheckQuestCases(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        var player = checked((long)role);
        Task<SC_Task_ActionUpdate> Report(ulong id) => client.Request(10303,
            new CS_Task_ActionUpdate { TaskType = 1, ActionId = id, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser);
        Task<SC_Case_Data> Cases() => client.Request(10700, new CS_Case_Data(), 10701, SC_Case_Data.Parser);
        Task<SC_Case_Clue_Put> Put(params ClueStatus[] clues) => client.Request(10702,
            new CS_Case_Clue_Put { Clues = { clues } }, 10703, SC_Case_Clue_Put.Parser);
        async Task Progress(ulong step)
        {
            var update = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            Check(update.UpdatedData is { TaskType: 1, TaskId: 11003 } && update.UpdatedData.CurrentStep.StepId == step,
                $"Incorrect case step, expected {step}, received {update}");
        }

        Check((await Cases()).ProcessingCase.All(c => c.CaseId != 1002) &&
            (await Put(new ClueStatus { ClueId = 1002201 })).Result == (int)EnmTextCode.EnmTextCaseNotExist,
            "Locked case accepted a clue");
        var gains = new Dictionary<ulong, ulong>();
        foreach (var id in resources.Tables.Get<P_TaskSteps_QuestMain>(1100370).Actions)
        {
            Check((await Report(id)).Result == 0, $"Rejected case action {id}");
            if (id is 110037001 or 110037002)
            {
                var offer = await client.Read(10704, SC_Case_Receive_Ntf.Parser);
                Check(offer.CaseId == (id == 110037001 ? 1001UL : 1002UL) && offer.ClueStatus.Count == 0,
                    "Incorrect case or premature clue grant");
                if (id == 110037002)
                {
                    var intro = await client.Read(10709, SC_Case_Update_Ntf.Parser);
                    Check(intro.ProcessingCase is { CaseId: 1002, FinishedPhase: 1002102, ClueStatus.Count: 0 },
                        "Automatic introduction did not stop at the first clue stage");
                }
            }
            if (id is >= 110037003 and <= 110037005)
            {
                var clue = await client.Read(10705, SC_Case_NewClue_Ntf.Parser);
                Check(clue.ClueId == 1002201 + (id - 110037003) && clue.GainTime > 0,
                    $"Incorrect clue grant for action {id}");
                gains.Add(clue.ClueId, clue.GainTime);
            }
            await Progress(id == 110037005 ? 1100371UL : 1100370UL);
        }
        Check((await Report(110037100)).Result == 0, "Case tutorial failed");
        await Progress(11003200);
        Check((await Report(1100320000)).Result == 0, "Case board failed to open");
        await Progress(11003220);
        var board = (await Cases()).ProcessingCase.Single(c => c.CaseId == 1002);
        Check(board.FinishedPhase == 1002102 && board.ClueStatus.Count == 3 &&
            board.ClueStatus.All(c => !c.OnSlot && !c.Deduced && gains[c.ClueId] == c.GainTime),
            "Collecting clues should not complete deduction");

        var before = store.Load(player, false);
        var first = new ClueStatus { ClueId = 1002201, GainTime = 1, OnSlot = true, Deduced = true };
        Check((await Report(1100322000)).Result == (int)EnmTextCode.EnmTextActionNotProcessing &&
            (await Put(first, new ClueStatus { ClueId = 1002204 })).Result == (int)EnmTextCode.EnmTextCaseClueNotExist &&
            (await Put(new ClueStatus { ClueId = 1002201, NodeId = 1002202 })).Result ==
                (int)EnmTextCode.EnmTextCaseClueNodeConflict &&
            store.Load(player, false).Revision == before.Revision, "Invalid case actions persisted partial progress");
        var part = await Put(first);
        Check(part is { Result: 0, CaseId: 1002, FinishedPhase: 1002102 } &&
            part.Clues.Single() is { NodeId: 1002201, OnSlot: true, Deduced: true } &&
            part.Clues.Single().GainTime == gains[1002201] &&
            (await Put(first)).Result == (int)EnmTextCode.EnmTextCaseClueAlreadyPut, "Incorrect partial placement");

        var complete = await Put(new ClueStatus { ClueId = 1002202 }, new ClueStatus { ClueId = 1002203 });
        var changed = await client.Read(10709, SC_Case_Update_Ntf.Parser);
        Check(complete is { Result: 0, CaseId: 1002, FinishedPhase: 1002103, Clues.Count: 2 } &&
            changed.ReminderInfo is { IsReminder: true, ReminderPhase: 1002103 } &&
            changed.ProcessingCase is { CaseId: 1002, FinishedPhase: 1002103, ClueStatus.Count: 3 } &&
            changed.ProcessingCase.ClueStatus.All(c => c.OnSlot && c.Deduced && c.NodeId == c.ClueId),
            "The three clues did not advance exactly one case stage");
        await Progress(11003221);
        Check((await Cases()).ProcessingCase.Single(c => c.CaseId == 1002).Equals(changed.ProcessingCase),
            "Stored and announced case progress differ");
    }
}
