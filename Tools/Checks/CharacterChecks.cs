using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game.Inventory;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static async Task CheckCharacters(Client client, MongoPlayerStore store, ulong role, ResourceCatalog resources)
    {
        var id = (long)role;
        void Add(uint item, int count)
        {
            var view = store.Load(id, false);
            store.Apply(id, new InventoryChange(Guid.NewGuid(), item, count, view.Revision), old => old + count);
        }

        var list = await client.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser);
        var first = resources.Tables.Get<S_PlayerIniTable>(1).CharacterId.First();
        var hero = list.List.Single(c => c.CharacterId == first);
        Check(list.Result == 0 && hero is { Level: 1, BreakLevel: 0, InstId: > 0 }, "Invalid starting character");
        var inst = hero.InstId;
        var ascend = new CS_Character_Level_Break { InstId = inst };
        Check((await client.Request(10105, ascend, 10106, SC_Character_Level_Break.Parser)).Result == 3551,
            "Character broke through before reaching the level cap");
        var guide = new CS_Change_Guiding_Character_Req { CharacterId = (int)first };
        Check((await client.Request(10139, guide, 10140, SC_Change_Guiding_Character_Rsp.Parser)).Result == 0,
            "Guide target rejected");
        var toggle = new CS_Change_Material_Switch_Req { MaterialSwitchState = true };
        Check((await client.Request(10141, toggle, 10142, SC_Change_Material_Switch_Rsp.Parser)).Result == 0,
            "Guide switch rejected");

        Add(1, 50000);
        Add(11201004, 5);
        var before = store.Load(id, false);
        var level = new CS_Character_Level_Up
        {
            InstId = inst, Items = { new ItemIdCount { ItemId = 11201004, Count = 5 },
                new ItemIdCount { ItemId = 11201004, Count = 1 } }
        };
        Check((await client.Request(10103, level, 10104, SC_Character_Level_Up.Parser)).Result == 3506 &&
              store.Load(id, false).Revision == before.Revision, "Repeated item entries overspent inventory");
        level.Items.RemoveAt(1);
        var upgraded = await client.Request(10103, level, 10104, SC_Character_Level_Up.Parser);
        Check(upgraded is { Result: 0, CurrentData.Level: 20, CurrentData.Exp: 0 } &&
              upgraded.RecycleItems.Single() is { ItemId: 11201002, Count: 1 }, "Character overflow recycling failed");
        var books = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var refund = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var coins = await client.Read(10404, SC_Money_Update.Parser);
        var stats = await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
        Check(books.Items.Single() is { ItemId: 11201004, ItemNum: 0 } &&
              refund.Items.Single().ItemId == 11201002 && coins.Amount == before.Inventory[1] - 22480 &&
              stats.Data.InstId == inst, "Character upgrade notifications mismatch");
        Check((await client.Request(10103, level, 10104, SC_Character_Level_Up.Parser)).Result == 3503,
            "Upgrade skipped a required breakthrough");

        Add(11740004, 1);
        Add(41030001, 3);
        var partial = store.Load(id, false);
        Check((await client.Request(10105, ascend, 10106, SC_Character_Level_Break.Parser)).Result == 3555 &&
              store.Load(id, false).Revision == partial.Revision, "Failed breakthrough took part of the cost");
        Add(14020001, 3);
        var after = await client.Request(10105, ascend, 10106, SC_Character_Level_Break.Parser);
        Check(after is { Result: 0, CurrentData.BreakLevel: 1, CurrentData.Level: 20 }, "Breakthrough failed");
        Check((await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser)).Items.Count == 3 &&
              (await client.Read(10404, SC_Money_Update.Parser)).Amount == coins.Amount - 6000 &&
              (await client.Read(20802, SC_Outside_Attrib_Ntf.Parser)).Data.InstId == inst,
            "Breakthrough did not consume its materials or refresh attributes");
        var claim = new CS_Character_Break_Reward_Claim { InstId = inst, BreakLv = 1 };
        Check((await client.Request(10143, claim, 10144, SC_Character_Break_Reward_Claim.Parser)).Result == 1130,
            "A rank with no reward produced a claim");

        var talent = new CS_Talent_Level_Up { InstId = inst, NodeId = 1 };
        Check((await client.Request(10502, talent, 10503, SC_Talent_Level_Up.Parser)).Result == 1711,
            "Skill ignored its breakthrough requirement");
        Add(11401001, 2);
        talent.NodeId = 6;
        Check((await client.Request(10502, talent, 10503, SC_Talent_Level_Up.Parser))
            is { Result: 0, NodeInfo.Level: 1 }, "Talent attribute not activated");
        await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        await client.Read(10404, SC_Money_Update.Parser);
        var updated = await client.Read(20802, SC_Outside_Attrib_Ntf.Parser);
        Check(updated.Data.AttribData.Single(x => x.AttribType == 102).TotalMulti == 160,
            "Talent did not update attack multiplier");
        Check((await client.Request(10502, talent, 10503, SC_Talent_Level_Up.Parser)).Result == 1708,
            "One-time talent was accepted twice");
        Add(11801001, 1);
        var point = new CS_Constellation_Active_Req { UniqueId = inst, Point = 2 };
        Check((await client.Request(22802, point, 22803, SC_Constellation_Active_Rsp.Parser)).Result == 5301,
            "Constellation allowed a skipped point");
        point.Point = 1;
        Check((await client.Request(22802, point, 22803, SC_Constellation_Active_Rsp.Parser)).Result == 0,
            "Constellation activation failed");
        await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        Check((await client.Request(22802, point, 22803, SC_Constellation_Active_Rsp.Parser)).Result == 5300,
            "Constellation activated twice");
    }

    private static async Task VerifyCharacters(Client client)
    {
        var list = await client.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser);
        var hero = list.List.Single(x => x.CharacterId == 1001);
        var guide = await client.Request(10137, new CS_Character_Guide_Book_Req(), 10138, SC_Character_Guide_Book_Rsp.Parser);
        var talents = await client.Request(10500, new CS_Talent_Query(), 10501, SC_Talent_Query.Parser);
        var stars = await client.Request(22800, new CS_Constellation_Query_Req(), 22801, SC_Constellation_Query_Rsp.Parser);
        Check(hero is { Level: 20, BreakLevel: 1 } && guide is { CharacterId: 1001, MaterialSwitchState: true } &&
              talents.Infos.Single(x => x.InstId == hero.InstId).Nodes.Single() is { NodeId: 6, Level: 1 } &&
              stars.ConstellationElems.Single(x => x.UniqueId == hero.InstId).Points.Single() == 1,
            "Restart did not restore character growth and guide settings");
    }
}
