using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game;
using SilverPalace.Game.Inventory;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    private static async Task CheckGuide(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        const uint ticket = 21100001;
        var id = checked((long)role);

        Task<SC_Do_Gacha_Result> Draw(uint pool = 1001, bool multi = false) => client.Request(10720,
            new CS_Do_Gacha { PoolId = pool, IsMult = multi, ActionId = 123 }, 10721, SC_Do_Gacha_Result.Parser);

        Task<SC_Task_ActionUpdate> Report(ulong action) => client.Request(10303,
            new CS_Task_ActionUpdate { TaskType = 1, ActionId = action, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser);

        async Task<TaskStep> Progress(uint quest, ulong step, Update kind)
        {
            var update = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            var data = update.UpdatedData;
            Check(update.UpdateType == kind && data.TaskType == 1 && data.TaskId == quest &&
                data.CurrentStep.StepId == step, $"Expected {kind} for {quest}/{step}, received {update}");
            return data.CurrentStep;
        }

        Check((await Draw()).Result == (int)EnmTextCode.EnmTextGachaTaskGuideLocked,
            "Guide draw available outside the quest world");
        const ulong city = 100001001001;
        await client.Enter(role, city);
        Check((await client.Finish(role, city)).Result == 0, "Could not return to the guide");
        var initial = store.Load(id, false);
        Check(initial.Inventory.GetValueOrDefault(ticket) == 1, "The preceding quest step must grant one ticket");
        var open = await client.Request(10722, new CS_Get_Pool_Info(), 10723, SC_Get_Pool_Info.Parser);
        var pool = open.PoolInfo.Single(p => p.PoolId == 1001);
        Check(open is { Result: 0, IsFirstGacha: true, IsFirstMult: true } &&
            open.PoolInfo.Select(p => p.PoolId).SequenceEqual([1001u, 1002u, 2001u, 3001u, 4001u]) &&
            pool is { PoolId: 1001, Ret: 0, SingleCost: 1, MultCost: 10, MaxDrawCount: 0, TakeSelfSelectDraws: 200, AccumulateDrawCount: 0 } &&
            pool.CurrencyId.Single() == ticket &&
            open.PoolInfo.Where(p => p.PoolId != 1001).All(p => p.Ret == 1),
            "Initial pool list did not unlock only 1001 with sibling pools locked (ret=1)");
        Check((await Report(1100206101)).Result == (int)EnmTextCode.EnmTextActionNotProcessing &&
            (await Draw(4001)).Result == (int)EnmTextCode.EnmTextGachaTaskGuideLocked &&
            (await Draw(multi: true)).Result == (int)EnmTextCode.EnmTextGachaTaskGuideLocked &&
            store.Load(id, false).Revision == initial.Revision, "An invalid draw changed the quest or inventory");

        Check((await Report(1100206100)).Result == 0, "The optional guide prompt was rejected");
        var waiting = await Progress(11002, 11002061, Update.EtaskActionUpdateTypeNormal);
        Check(waiting.Actions.Single(a => a.ActionId == 1100206101).Progress == 0,
            "The prompt completed the item objective before the draw");

        var (stale, draft) = store.LoadGameplay(id);
        Check((await Report(1100206100)).Result == 0 && store.Load(id, false).Revision == stale.Revision,
            "Duplicate prompt produced a second write");
        store.Apply(id, new InventoryChange(Guid.NewGuid(), ticket, -1, stale.Revision), old => old - 1);
        // A separate inventory write wins the race. A stale command must not grant a draw or currency.
        draft!.Characters.GuideDrawn = true;
        try
        {
            store.SaveGameplay(stale, draft, new Dictionary<uint, long> { [1] = 0, [ticket] = 1 }, null);
            throw new InvalidOperationException("A stale gameplay transaction overwrote the newer inventory");
        }
        catch (RuleViolation e) when (e.Code == "revision_conflict") { }
        var empty = store.Load(id, false);
        Check(empty.Revision == stale.Revision + 1 && empty.Inventory[1] == stale.Inventory[1] &&
            !empty.Inventory.ContainsKey(ticket) && !store.LoadGameplay(id).State!.Characters.GuideDrawn &&
            (await Draw()).Result == (int)EnmTextCode.EnmTextGachaCostErr &&
            store.Load(id, false).Revision == empty.Revision, "The guide draw succeeded without a ticket");
        store.Apply(id, new InventoryChange(Guid.NewGuid(), ticket, 1, empty.Revision), old => old + 1);

        var draw = await Draw();
        Check(draw.Result == 0 && draw.Cost.Single() is { ItemId: ticket, Count: 1 } &&
            draw.PoolInfo.Single() is
            {
                PoolId: 1001, Ret: 0, SingleCost: 1, MultCost: 10,
                SsrTriggerLeftDraw: 79, TakeSelfSelectDraws: 200, AccumulateDrawCount: 1, DailyDrawLimit: 9998
            }, "Invalid draw receipt");
        var cost = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var rewards = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        Check(cost.Reason == EnmItemReason.EnmItemChangeGachaCost &&
            cost.Items.Single() is { ItemId: ticket, ItemNum: 0 } &&
            rewards.Reason == EnmItemReason.EnmItemChangeTask && rewards.Items.Count == 3 &&
            rewards.Items.Any(i => i.ItemId == 11201003 && i.ItemNum == initial.Inventory.GetValueOrDefault(i.ItemId) + 5) &&
            rewards.Items.Any(i => i.ItemId == 12240001 && i.ItemNum == initial.Inventory.GetValueOrDefault(i.ItemId) + 5) &&
            rewards.Items.Any(i => i.ItemId == 11401001 && i.ItemNum == initial.Inventory.GetValueOrDefault(i.ItemId) + 3),
            "Incorrect ticket or quest item balances");
        var fragMoneyType = resources.Tables.Rows<P_MoneyTable>().Single(m => m.ItemID == 21100003).MoneyType;
        var money = new[]
        {
            await client.Read(10404, SC_Money_Update.Parser),
            await client.Read(10404, SC_Money_Update.Parser),
            await client.Read(10404, SC_Money_Update.Parser)
        };
        Check(money.Any(m => m.Type == 3 && m.Amount == initial.Inventory[770002] + 50) &&
            money.Any(m => m.Type == 1 && m.Amount == initial.Inventory[1] + 40000) &&
            money.Any(m => m.Type == fragMoneyType && m.Amount == initial.Inventory.GetValueOrDefault(21100003u) + 3),
            "Missing quest or first-obtain fragment currency rewards");
        var grant = await client.Read(10107, SC_Character_Newcomer_Ntf.Parser);
        var icons = await client.Read(23916, SC_Profile_Head_Icon_Unlock_Ntf.Parser);
        var stats = await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
        var award = await client.Read(10206, SC_Precious_Award_Show_Ntf.Parser);
        Check(grant.Newcomer is { CharacterId: 1004, Level: 1 } && icons.UnlockedHeadIconList.Single() == 22210003 &&
            stats.Data.InstId == grant.Newcomer.InstId && stats.Data.AttribData.Any(a => a.AttribType == 101 && a.TotalBase > 0) &&
            award.Source == EnmItemReason.EnmItemChangeGachaReward &&
            award.Items.Single() is { ItemId: 11041004, IsNew: true } guideAward &&
            guideAward.ExtraItems.Single() is { ItemId: 21100003, Count: 3 },
            "Missing guide character, icon, attributes, draw display or first-obtain fragments");
        Check((await client.Read(10117, SC_Player_Level_Data_Ntf.Parser)) is
            { BeforeList: { TeamLevel: 6, TeamExp: 100 }, UpdateList: { TeamLevel: 8, TeamExp: 125 } },
            "Incorrect team level after 11002");
        var done = await Progress(11002, 11002061, Update.EtaskActionUpdateTypeFinish);
        Check(done.Actions.Single(a => a.ActionId == 1100206101).Progress == 1, "Missing item objective completion");
        foreach (var next in resources.Tables.Get<P_TasksList_QuestMain>(11002).NextTasks)
            await Progress(next, resources.Tables.Get<P_TasksList_QuestMain>(next).Steps[0], Update.EtaskActionUpdateTypeNew);
        var unlocked = await client.Read(10315, SC_Task_Accept_Info_Ntf.Parser);
        Check(unlocked.Type == ETaskAcceptInfoNtfType.Unlock && unlocked.TaskAcceptInfos.Single().TaskId == 31009,
            "Missing offer after 11002");

        var (view, state) = store.LoadGameplay(id);
        Check(state is { Characters.GuideDrawn: true } && state.Characters.Owned.Values.Count(c => c.CharacterId == 1004) == 1 &&
            state.Quests.Finished.Contains(new(1, 11002)) && state.Quests.Active.Any(t => t.Key.Id == 11003 && t.Step == 11003001) &&
            !view.Inventory.ContainsKey(11041004) && view.Inventory.GetValueOrDefault(ticket) == 0, "Guide progress was not saved");
        var unlockedPool = await client.Request(10722, new CS_Get_Pool_Info(), 10723, SC_Get_Pool_Info.Parser);
        var p1001 = unlockedPool.PoolInfo.Single(p => p.PoolId == 1001);
        var p2001 = unlockedPool.PoolInfo.Single(p => p.PoolId == 2001);
        var p3001 = unlockedPool.PoolInfo.Single(p => p.PoolId == 3001);
        var p4001 = unlockedPool.PoolInfo.Single(p => p.PoolId == 4001);
        Check(unlockedPool is { Result: 0, IsFirstGacha: false, IsFirstMult: true } &&
            unlockedPool.PoolInfo.Select(p => p.PoolId).SequenceEqual([1001u, 1002u, 2001u, 3001u, 4001u]) &&
            unlockedPool.PoolInfo.All(p => p.Ret == 0) &&
            p1001 is { PoolId: 1001, Ret: 0, SingleCost: 1, MultCost: 10, TakeSelfSelectDraws: 200, AccumulateDrawCount: 1, DailyDrawLimit: 9998 } &&
            p2001 is { SsrTriggerLeftDraw: 100, SsrupTriggerLeftDraw: 100 } &&
            p3001 is { SsrTriggerLeftDraw: 80, SsrupTriggerLeftDraw: 80 } &&
            p4001 is { MaxDrawCount: 50, AccumulateDrawCount: 0 } &&
            (await Draw()).Result == (int)EnmTextCode.EnmTextGachaCostErr &&
            store.Load(id, false).Revision == view.Revision, "Pools did not unlock properly after the tutorial draw");
    }
}
