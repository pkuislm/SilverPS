using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;
using RewardState = Pb.Network.EnmPlayerLevelRewardState;

internal static partial class NetworkChecks
{
    private static Task<SC_Player_Level_Reward_Data_Rsp> LevelRewards(Client client) =>
        client.Request(23930, new CS_Player_Level_Reward_Data_Req(), 23931, SC_Player_Level_Reward_Data_Rsp.Parser);

    private static Task<SC_Player_Level_Reward_Claim_Rsp> ClaimLevelRewards(Client client) =>
        client.Request(23932, new CS_Player_Level_Reward_Claim_Req(), 23933, SC_Player_Level_Reward_Claim_Rsp.Parser);

    private static async Task CheckLockedLevelRewards(Client client, ulong role, MongoPlayerStore store)
    {
        // LevelRewardUI has DefaultUnlock=1 in C_SystemIDTable; verify query works without prematurely claiming.
        var revision = store.Load((long)role, false).Revision;
        var data = await LevelRewards(client);
        Check(data.Result == 0 && data.Nodes.Count > 0 && store.Load((long)role, false).Revision == revision,
            "Level rewards query failed or mutated role state");
    }

    private static async Task CheckLevelRewards(Client client, ulong role, ResourceCatalog resources, MongoPlayerStore store)
    {
        var id = (long)role;
        var (before, state) = store.LoadGameplay(id);
        var data = await LevelRewards(client);
        var levels = resources.Tables.Rows<P_TeamLevelTable>().Select(row => row.ID).Order().ToArray();
        var expected = levels.Where(level => level <= 10).ToArray();
        Check(state is { TeamLevel: 10 } && data.Result == 0 && data.Nodes.Select(n => n.Level).SequenceEqual(levels) &&
              data.Nodes.Where(n => n.IsMilestone).Select(n => n.Level).SequenceEqual(new uint[] { 20, 30, 40, 50, 60, 70 }) &&
              data.Nodes.All(n => n.State == (n.Level <= 10 ? RewardState.Claimable : RewardState.NotReached)),
            "Level reward list omitted nodes or misreported milestones and availability");

        var claim = await ClaimLevelRewards(client);
        Check(claim.Result == 0 && claim.ClaimedLevels.SequenceEqual(expected), "One-click claim did not cover levels 1–10");
        var bag = await client.Read(10212, SC_Item_Bag_Change_Ntf.Parser);
        var money = new[] { await client.Read(10404, SC_Money_Update.Parser), await client.Read(10404, SC_Money_Update.Parser) };
        var (after, saved) = store.LoadGameplay(id);
        var items = new Dictionary<uint, int>
        {
            [11201002] = 4, [12230001] = 4, [21900001] = 2, [14300002] = 6,
            [14300001] = 1, [21100001] = 1, [21308001] = 1
        };
        long Total(uint item, int quantity) => before.Inventory.GetValueOrDefault(item) + quantity;
        Check(bag.Reason == EnmItemReason.EnmItemChangePlayerLevelReward && bag.Items.Count == items.Count &&
              items.All(p => bag.Items.Single(i => i.ItemId == p.Key).ItemNum == Total(p.Key, p.Value) &&
                             after.Inventory[p.Key] == Total(p.Key, p.Value)) &&
              money.Single(m => m.Type == 1).Amount == Total(1, 16000) && after.Inventory[1] == Total(1, 16000) &&
              money.Single(m => m.Type == 3).Amount == Total(770002, 100) && after.Inventory[770002] == Total(770002, 100) &&
              saved!.ClaimedLevels.SetEquals(expected) && after.Revision == before.Revision + 1,
            "Level rewards or their notifications did not match the fixed drops in one save");
        var replay = await ClaimLevelRewards(client);
        Check(replay.Result == 6200 && replay.ClaimedLevels.Count == 0 && store.Load(id, false).Revision == after.Revision,
            "Level reward replay wrote to the role");
    }

    private static async Task VerifyLevelRewards(Client client)
    {
        var data = await LevelRewards(client);
        Check(data.Result == 0 && data.Nodes.Count(n => n.State == RewardState.Claimed) == 10 &&
              data.Nodes.All(n => n.State == (n.Level <= 10 ? RewardState.Claimed : RewardState.NotReached)) &&
              (await ClaimLevelRewards(client)).Result == 6200, "Restart lost claimed level rewards");
    }
}
