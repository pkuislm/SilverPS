using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game.Inventory;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static async Task CheckMotives(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        var id = (long)role;
        var query = await client.Request(20162, new CS_Motive_Query { Page = 1 }, 20163, SC_Motive_Query.Parser);
        var weapon = query.MotiveElems.Single(m => m.MotiveId == 12031001);
        var uid = weapon.MotiveUniqId;
        Check(query is { Result: 0, PageCur: 1, PageMax: > 0 } &&
              weapon is { Level: 1, Refine: 1, BreakLevel: 0, ClaimTime: > 0, MotiveUniqId: > 0 } &&
              !store.Load(id, false).Inventory.ContainsKey(weapon.MotiveId), "Quest motive was not an independent instance");
        var hero = store.LoadGameplay(id).State!.Characters.MainInstanceId;
        var equip = new CS_Motive_Equip { InstId = hero, MotiveUniqId = uid };
        async Task<PBCharacterAttribData> EquipmentChange(ulong expected)
        {
            var character = (await client.Read(10114, SC_Character_Update_Ntf.Parser)).Characters.Single();
            var attributes = (await client.Read(20802, SC_Outside_Attrib_Ntf.Parser)).Data;
            Check(character.InstId == hero && character.MotiveUniqId == expected && attributes.InstId == hero,
                "Equipment notifications were not correlated with the hero");
            return attributes;
        }
        Check((await client.Request(20150, equip, 20151, SC_Motive_Equip.Parser)).Result == 0, "Motive equip failed");
        var equipped = await EquipmentChange(uid);
        var revision = store.Load(id, false).Revision;
        var ascend = new CS_Motive_Break { MotiveUniqId = uid };
        Check((await client.Request(20150, equip, 20151, SC_Motive_Equip.Parser)).Result == 2600 &&
              (await client.Request(20156, new CS_Motive_Decompose { MotiveUniqIds = { uid } },
                  20157, SC_Motive_Decompose.Parser)).Result == 2605 &&
              (await client.Request(20164, ascend, 20165, SC_Motive_Break.Parser)).Result == 2641 &&
              store.Load(id, false).Revision == revision, "Invalid equip or premature breakthrough mutated the role");
        var unequip = new CS_Motive_Unequip { InstId = hero, MotiveUniqId = uid };
        Check((await client.Request(20160, unequip, 20161, SC_Motive_Unequip.Parser)).Result == 0, "Motive unequip failed");
        var bare = await EquipmentChange(0);
        Check(equipped.AttribData.Single(x => x.AttribType == 101).TotalBase ==
              bare.AttribData.Single(x => x.AttribType == 101).TotalBase + 1320000 &&
              equipped.AttribData.Single(x => x.AttribType == 102).TotalBase ==
              bare.AttribData.Single(x => x.AttribType == 102).TotalBase + 231000 &&
              equipped.AttribData.Single(x => x.AttribType == 102).TotalMulti ==
              bare.AttribData.Single(x => x.AttribType == 102).TotalMulti + 800,
            "Motive base HP, base attack or attack modifier not removed");
        Check((await client.Request(20150, equip, 20151, SC_Motive_Equip.Parser)).Result == 0, "Motive re-equip failed");
        await EquipmentChange(uid);
        var locked = await client.Request(20158, new CS_Motive_Lock { MotiveUniqId = uid, LockState = true },
            20159, SC_Motive_Lock.Parser);
        Check(locked is { Result: 0, LockState: true } &&
              (await client.Read(20166, SC_Motive_Add_Ntf.Parser)).MotiveElems.Single().LockState == 1, "Motive lock failed");
        var abuse = new CS_Motive_LevelUp { MotiveUniqId = uid, MotiveUniqIds = { uid } };
        Check((await client.Request(20152, abuse, 20153, SC_Motive_LevelUp.Parser)).Result == 2620,
            "Motive consumed itself");

        void Supply(uint item, int amount)
        {
            var current = store.Load(id, false);
            store.Apply(id, new InventoryChange(Guid.NewGuid(), item, amount, current.Revision), old => old + amount);
        }
        Supply(1, 12000);
        Supply(12230001, 9);
        var before = store.Load(id, false);
        var request = new CS_Motive_LevelUp
            { MotiveUniqId = uid, Items = { new ItemIdCount { ItemId = 12230001, Count = 9 } } };
        var overspend = request.Clone();
        overspend.Items.Add(new ItemIdCount { ItemId = 12230001, Count = checked((uint)before.Inventory[12230001]) });
        Check((await client.Request(20152, overspend, 20153, SC_Motive_LevelUp.Parser)).Result == 2626 &&
              store.Load(id, false).Revision == before.Revision, "Repeated motive costs bypassed the inventory limit");
        var level = await client.Request(20152, request, 20153, SC_Motive_LevelUp.Parser);
        Check(level is { Result: 0, OldLevel: 1, NewLevel: 20, Exp: 0 } && level.RecycleItems.Count == 0,
            "Motive did not stop at the first breakthrough cap");
        var items = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var coins = await client.Read(10404, SC_Money_Update.Parser);
        var update = await client.Read(20166, SC_Motive_Add_Ntf.Parser);
        var stats = await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
        Check(items.Items.Single().ItemNum == before.Inventory[12230001] - 9 &&
              coins.Amount == before.Inventory[1] - 8580 && update.MotiveElems.Single().Level == 20 &&
              stats.Data.AttribData.Single(x => x.AttribType == 101).TotalBase >
              equipped.AttribData.Single(x => x.AttribType == 101).TotalBase, "Motive upgrade notifications mismatch");
        var template = resources.Tables.Get<P_MotiveTable>(weapon.MotiveId).BreakTemplateID;
        var cost = resources.Tables.Rows<P_MotiveBreakTemplateTable>().Single(x => x.TemplateID == template && x.BreakLevel == 0);
        Supply(cost.CostItemID.Single(), checked((int)cost.CostItemCount.Single()));
        Check((await client.Request(20164, ascend, 20165, SC_Motive_Break.Parser))
            is { Result: 0, OldBreakLevel: 0, NewBreakLevel: 1 }, "Motive breakthrough failed");
        await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        Check((await client.Read(10404, SC_Money_Update.Parser)).Amount == coins.Amount - cost.CostCurrency &&
              (await client.Read(20166, SC_Motive_Add_Ntf.Parser)).MotiveElems.Single().BreakLevel == 1,
            "Motive breakthrough did not charge or refresh");
        await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
        await CheckMotiveMaterials(client, id, resources, store);
    }

    private static async Task CheckMotiveMaterials(Client client, long id, ResourceCatalog resources, MongoPlayerStore store)
    {
        var (view, state) = store.LoadGameplay(id);
        var player = new OnlinePlayer(new RoleProfile(id, "", "", 0, 0, 0, 0), Guid.NewGuid(), 1);
        var ctx = new GameplayContext(player, state!, view, resources.Tables);
        var motives = new MotiveService(resources.Tables, new CharacterService(resources.Tables), TimeProvider.System);
        ulong Grant(uint item)
        {
            Check(motives.TryGrant(ctx, item, 1), $"Failed to grant motive {item}");
            return ctx.State.Motives.LastId;
        }
        var target = Grant(12032001);
        var same = Grant(12032001);
        var spare = Grant(12032001);
        var other = Grant(12033001);
        var sr = Grant(12041001);
        var souvenir = Grant(12042004);
        var ssr = Grant(12051001);
        store.SaveGameplay(view, ctx.State, new Dictionary<uint, long>(), null);

        Task<SC_Motive_RefineUp> Refine(params ulong[] materials) =>
            client.Request(20154, new CS_Motive_RefineUp { MotiveUniqId = target, RefineMotiveUniqIds = { materials } },
                20155, SC_Motive_RefineUp.Parser);
        Task<SC_Decompose_Motive> Decompose(params ulong[] materials) =>
            client.Request(22200, new CS_Decompose_Motive { MotiveUniqIds = { materials } }, 22201, SC_Decompose_Motive.Parser);
        var revision = store.Load(id, false).Revision;
        Check((await Refine(same, same)).Result == 2606 && (await Refine(same, other)).Result == 2621 &&
              store.Load(id, false).Revision == revision, "Invalid refinement consumed a motive");
        var refined = await Refine(same);
        var consumed = await client.Read(20167, SC_Motive_Remove_Ntf.Parser);
        var changed = await client.Read(20166, SC_Motive_Add_Ntf.Parser);
        Check(refined is { Result: 0, OldRefine: 1, CurrentRefine: 2 } && refined.MotiveUniqId == target &&
              consumed.Reason == EnmItemReason.EnmItemChangeMotiveRefineUp && consumed.MotiveUniqIds.Single() == same &&
              changed.MotiveElems.Single().MotiveUniqId == target && changed.MotiveElems.Single().Refine == 2,
            "Refinement did not consume the selected copy and update the target");

        var before = store.Load(id, false);
        Check((await Decompose()).Result == 207 && (await Decompose(spare, spare)).Result == 2606 &&
              (await Decompose(Enumerable.Repeat(spare, 501).ToArray())).Result == 4500 &&
              (await Decompose(spare, same)).Result == 2601 && (await Decompose(spare, sr)).Result == 2607 &&
              (await Decompose(spare, target)).Result == 2609 && (await Decompose(souvenir)).Result == 2610 &&
              (await Decompose(ssr)).Result == 2608 && store.Load(id, false).Revision == before.Revision,
            "Invalid decompose batch was accepted or mutated the role");

        async Task CheckRewards(ItemIdCount reward, uint item, uint count, params ulong[] removed)
        {
            var bag = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
            var deleted = await client.Read(20167, SC_Motive_Remove_Ntf.Parser);
            var saved = store.LoadGameplay(id);
            var total = before.Inventory.GetValueOrDefault(item) + count;
            Check(reward.ItemId == item && reward.Count == count && bag.Items.Single().ItemId == item &&
                  bag.Items.Single().ItemNum == total && bag.Reason == EnmItemReason.EnmItemChangeDecomposeMotives &&
                  deleted.Reason == bag.Reason && deleted.MotiveUniqIds.SequenceEqual(removed) &&
                  saved.View.Inventory[item] == total && removed.All(uid => !saved.State!.Motives.Owned.ContainsKey(uid)),
                "Motive decomposition reward, saved balance or removal notification mismatch");
        }
        var legacy = await client.Request(20156, new CS_Motive_Decompose { MotiveUniqIds = { spare, other } },
            20157, SC_Motive_Decompose.Parser);
        Check(legacy.Result == 0, "Three-star decompose failed");
        await CheckRewards(legacy.RecycleItems.Single(), 12220001, 2, spare, other);
        revision = store.Load(id, false).Revision;
        Check((await Decompose(spare, other)).Result == 2601 && store.Load(id, false).Revision == revision,
            "Replaying decomposition through the other command granted another reward");
        Check((await client.Request(20158, new CS_Motive_Lock { MotiveUniqId = sr, LockState = false },
                  20159, SC_Motive_Lock.Parser)).Result == 0 &&
              (await client.Read(20166, SC_Motive_Add_Ntf.Parser)).MotiveElems.Single().LockState == 0,
            "Four-star motive unlock failed");
        var current = await Decompose(sr);
        Check(current.Result == 0, "Four-star decompose failed");
        await CheckRewards(current.RewardItems.Single(), 12230001, 3, sr);
    }

    private static async Task VerifyMotives(Client client)
    {
        var query = await client.Request(20162, new CS_Motive_Query { Page = 1 }, 20163, SC_Motive_Query.Parser);
        var weapon = query.MotiveElems.Single(m => m.MotiveId == 12031001);
        var roster = await client.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser);
        Check(weapon is { Level: 20, BreakLevel: 1, LockState: 1 } &&
              query.MotiveElems.Single(m => m.MotiveId == 12032001).Refine == 2 &&
              roster.List.Single(x => x.CharacterId == 1001).MotiveUniqId == weapon.MotiveUniqId,
            "Restart lost quest motive, growth, lock or equipment");
    }
}
