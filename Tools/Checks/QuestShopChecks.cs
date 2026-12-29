using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game.Inventory;
using SilverPalace.Resource;
using Update = Pb.Network.EnmTaskActionUpdateType;

internal static partial class NetworkChecks
{
    private static async Task CheckQuestShop(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        const ulong city = 100001001001;
        var id = checked((long)role);
        var steps = resources.Tables.Get<P_TasksList_QuestMain>(11003).Steps;
        Task<SC_Task_ActionUpdate> Report(ulong action) => client.Request(10303,
            new CS_Task_ActionUpdate { TaskType = 1, ActionId = action, Progress = 1 }, 10304, SC_Task_ActionUpdate.Parser);

        async Task Progress(uint quest, ulong step, Update kind = Update.EtaskActionUpdateTypeNormal)
        {
            var notice = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
            Check(notice.UpdateType == kind && notice.UpdatedData.TaskType == 1 &&
                notice.UpdatedData.TaskId == quest && notice.UpdatedData.CurrentStep.StepId == step,
                $"Expected {kind} for {quest}/{step}, received {notice}");
        }

        async Task AdvanceTo(ulong first, ulong stop)
        {
            var start = steps.IndexOf(first);
            var end = steps.IndexOf(stop);
            Check(start >= 0 && end > start, $"Missing quest 11003 segment {first} to {stop}");
            for (var i = start; i < end; i++)
            {
                var step = resources.Tables.Get<P_TaskSteps_QuestMain>(steps[i]);
                var actions = step.Actions.Where(a => resources.Tables.Get<P_TaskActions_QuestMain>(a).Necessary).ToArray();
                if (actions.Length == 0) actions = [step.Actions[0]];
                foreach (var action in actions)
                {
                    var ack = await Report(action);
                    Check(ack is { Result: 0, Progress: 1 } && ack.ActionId == action, $"Rejected action {action}: {ack}");
                    await Progress(11003, action == actions[^1] ? steps[i + 1] : step.ID);
                }
                if (steps[i + 1] is 1100304 or 1100313)
                {
                    var time = await client.Read(20007, SC_GameTime_Slip_Ntf.Parser);
                    Check(time.SlipToTime == 720 && time.CurWeather == (steps[i + 1] == 1100304 ? 1 : 4),
                        $"Incorrect time or weather at step {steps[i + 1]}: {time}");
                }
            }
        }

        await client.Enter(role, city);
        var entered = await client.Finish(role, city);
        Check(entered.Result == 0 && entered.TaskData.ProcessingTasks.Any(t =>
            t.TaskId == 11003 && t.CurrentStep.StepId == 11003001), "Missing café quest after entering the city");
        await AdvanceTo(11003001, 11003040);
        Check((await Report(1100304000)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Client advanced the meal objective without placing an order");
        await CheckCafeOrder(client, role, store);
        await AdvanceTo(1100305, 1100370);
        await CheckQuestCases(client, role, resources, store);
        await AdvanceTo(11003221, 11003172);

        var before = store.Load(id, false).Inventory;
        Check((await Report(1100317200)).Result == 0, "Quest 11003 finale was rejected");
        var items = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var drops = new Dictionary<uint, int>
        {
            [11201003] = 5, [12240001] = 5, [21900003] = 1, [21900006] = 1, [21900013] = 1
        };
        Check(items.Reason == EnmItemReason.EnmItemChangeTask && items.Items.Count == drops.Count &&
            drops.All(d => items.Items.Any(i => i.ItemId == d.Key && i.ItemNum == before.GetValueOrDefault(d.Key) + d.Value)),
            $"Incorrect 11003 item rewards: {items}");
        var money = new[] { await client.Read(10404, SC_Money_Update.Parser), await client.Read(10404, SC_Money_Update.Parser) };
        Check(money.Any(m => m.Type == 1 && m.Amount == before[1] + 40000) &&
              money.Any(m => m.Type == 3 && m.Amount == before[770002] + 50), "Incorrect 11003 currency rewards");
        Check(await client.Read(10117, SC_Player_Level_Data_Ntf.Parser) is
            { BeforeList: { TeamLevel: 8, TeamExp: 125 }, UpdateList: { TeamLevel: 10, TeamExp: 50 } },
            "Incorrect 11003 experience reward");
        await Progress(11003, 11003172, Update.EtaskActionUpdateTypeFinish);
        await Progress(41005, 41005009, Update.EtaskActionUpdateTypeNew);
        await Progress(99988, 9998800, Update.EtaskActionUpdateTypeNew);
        Check((await Report(999880000)).Result == 0, "Could not enter level gate");
        await Progress(99988, 9998801);
        Check((await Report(999880100)).Result == (int)EnmTextCode.EnmTextActionNotProcessing,
            "Client bypassed the level 16 requirement");
        await client.Enter(role, WorldMap);
        var world = await client.Finish(role, WorldMap);
        Check(world is { Result: 0, MapId: WorldMap, WorldMapId: WorldMap } &&
            world.TaskData.FinishedTasks.Any(t => t.TaskId == 11003) &&
            world.TaskData.ProcessingTasks.Any(t => t.TaskId == 99988 && t.CurrentStep.StepId == 9998801) &&
            world.TaskData.ProcessingTasks.All(t => t.TaskId is not (11003 or 11004 or 11009)),
            "World snapshot lost the completed chapter or skipped the level gate");
    }

    private static async Task CheckCafeOrder(Client client, ulong role, MongoPlayerStore store)
    {
        var id = checked((long)role);
        Task<SC_Shop_Goods> Menu(int shop) =>
            client.Request(10400, new CS_Shop_Goods { ShopId = shop }, 10401, SC_Shop_Goods.Parser);
        Task<SC_Shop_Buy> Buy(params ShopGoodsDesc[] items) => client.Request(10402,
            new CS_Shop_Buy { ShopId = 202, Goods = { items } }, 10403, SC_Shop_Buy.Parser);
        var first = new ShopGoodsDesc { Id = 20100001, Num = 1 };
        var second = new ShopGoodsDesc { Id = 20200002, Num = 1 };
        var menu = await Menu(202);
        Check(menu is { Result: 0, ShopId: 202, Goods.Count: 6 } &&
            menu.Goods.All(g => g.MoneyId == 1 && g.PrecondMet) &&
            menu.Goods.Single(g => g.Id == first.Id).MoneyNum == 1000 &&
            menu.Goods.Single(g => g.Id == second.Id).MoneyNum == 2000,
            $"Unexpected café menu: {menu}");
        var initial = store.Load(id, false);
        Check((await Menu(-1)) is { Result: 2110, ShopId: -1 } && (await Buy()).Result == 2115 &&
            (await Buy(first, new ShopGoodsDesc { Id = 20100004, Num = 1 })).Result == 2112 &&
            (await Buy(new ShopGoodsDesc { Id = first.Id, Num = uint.MaxValue })).Result == 2115 &&
            (await Buy(first, first)).Result == 2115 && store.Load(id, false).Revision == initial.Revision,
            "Invalid order changed the role or accepted a product from another café");

        // Leave just enough to pay the first line. Neither item may settle on its own.
        var reserve = checked((int)initial.Inventory[1] - 1000);
        store.Apply(id, new InventoryChange(Guid.NewGuid(), 1, -reserve, initial.Revision), old => old - reserve);
        var low = store.Load(id, false);
        Check((await Buy(first, second)).Result == 2102 && store.Load(id, false).Revision == low.Revision,
            "A partially affordable meal was charged");
        store.Apply(id, new InventoryChange(Guid.NewGuid(), 1, reserve, low.Revision), old => old + reserve);

        var order = await Buy(first, second);
        Check(order is { Result: 0, ShopId: 202 } && order.Goods.SequenceEqual(new[] { first, second }),
            "Purchase receipt did not match the cart");
        var coins = await client.Read(10404, SC_Money_Update.Parser);
        var a = await client.Read(10602, SC_Buff_Add.Parser);
        var b = await client.Read(10602, SC_Buff_Add.Parser);
        var progress = await client.Read(10302, SC_Task_ProgressUpdate_Ntf.Parser);
        Check(coins.Type == 1 && coins.Amount == initial.Inventory[1] - 3000 &&
            a.Data is { Id: 130001, AttachTime: > 0, LeftTime: -1, LeftBattle: 3 } &&
            b.Data is { Id: 110002, AttachTime: > 0, LeftTime: -1, LeftBattle: 5 } &&
            progress.UpdateType == Update.EtaskActionUpdateTypeNormal &&
            progress.UpdatedData is { TaskType: 1, TaskId: 11003, CurrentStep.StepId: 1100305 },
            "Café purchase did not commit the total, meal effects and task progress together");
        var saved = store.Load(id, false);
        var sync = await client.Request(10600, new CS_Buff_Sync(), 10601, SC_Buff_Sync.Parser);
        Check(sync.Result == 0 && sync.Data.Count == 2 && sync.Data.Contains(a.Data) && sync.Data.Contains(b.Data) &&
            saved.Inventory[1] == coins.Amount && !saved.Inventory.ContainsKey(21207001) &&
            !saved.Inventory.ContainsKey(21207011) && (await Menu(202)).Result == 0 &&
            (await Buy(first, second)).Result == 2119 && store.Load(id, false).Revision == saved.Revision,
            "Replaying the café order charged twice or the saved meal effects were inconsistent");
    }
}
