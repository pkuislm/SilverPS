using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using Code = Pb.Network.EnmTextCode;
using RewardState = Pb.Network.EnmPlayerLevelRewardState;

namespace SilverPalace.Game.Quests;

public sealed partial class QuestService
{
    private readonly P_TeamLevelTable[] _rewardLevels = tables.Rows<P_TeamLevelTable>()
        .Where(row => row.ID > 0).OrderBy(row => row.ID).ToArray();
    private readonly Dictionary<uint, uint> _breakthroughTasks = tables.Rows<P_WorldLevelTable>()
        .Where(row => row.RequireTeamLevel > 0).ToDictionary(row => row.RequireTeamLevel, row => row.RequestTaskId);
    private readonly bool _levelRewardsDefaultUnlocked = IsLevelRewardsDefaultUnlocked(tables);

    private static bool IsLevelRewardsDefaultUnlocked(SilverPalace.Resource.ITableManager tables)
    {
        if (tables.TryGet("C_SystemIDTable", out var sysTable))
        {
            foreach (var row in sysTable.Rows)
            {
                if (row.Has("SubModuleName") &&
                    string.Equals(row.GetText("SubModuleName"), "LevelRewardUI", StringComparison.OrdinalIgnoreCase))
                {
                    return (row.TryGet<uint>("DefaultUnlock", out var u) && u != 0) ||
                           (row.TryGet<int>("DefaultUnlock", out var i) && i != 0);
                }
            }
        }
        return true;
    }

    private bool LevelRewardsUnlocked(QuestState quests) => _levelRewardsDefaultUnlocked;

    private RewardState LevelRewardStatus(GameplayState state, uint level, bool unlocked)
    {
        if (state.ClaimedLevels.Contains(level)) return RewardState.Claimed;
        if (!unlocked || state.TeamLevel < level) return RewardState.NotReached;
        if (_breakthroughTasks.TryGetValue(level, out var task) && !state.Quests.Finished.Contains(new(1, task)))
            return RewardState.NotReached;
        return RewardState.Claimable;
    }

    public SC_Player_Level_Reward_Data_Rsp LevelRewards(GameplayContext ctx, CS_Player_Level_Reward_Data_Req req)
    {
        var unlocked = LevelRewardsUnlocked(ctx.State.Quests);
        var response = new SC_Player_Level_Reward_Data_Rsp();
        foreach (var row in _rewardLevels)
            response.Nodes.Add(new PlayerLevelRewardNode
            {
                Level = row.ID, IsMilestone = _breakthroughTasks.ContainsKey(row.ID),
                State = LevelRewardStatus(ctx.State, row.ID, unlocked)
            });
        return response;
    }

    public SC_Player_Level_Reward_Claim_Rsp ClaimLevelRewards(GameplayContext ctx, CS_Player_Level_Reward_Claim_Req req)
    {
        var state = ctx.State;
        if (!LevelRewardsUnlocked(state.Quests)) throw new RuleViolation(Code.EnmTextNotUnlock);
        var pending = _rewardLevels.Where(row => LevelRewardStatus(state, row.ID, true) == RewardState.Claimable).ToArray();
        if (pending.Length == 0) throw new RuleViolation(Code.EnmTextPlayerLevelRewardNoClaimable);
        if (state.ClaimedLevels.Count + pending.Length > (int)EnmSizeLimit.MaxPlayerLevelRewardClaimedLen)
            throw new RuleViolation(Code.EnmTextPlayerLevelRewardClaimOverflow);

        var before = Pending(state);
        var response = new SC_Player_Level_Reward_Claim_Rsp();
        foreach (var row in pending)
        {
            if (!tables.TryGet<P_DropTable_System>(row.LevelRewardDrop, out var drop) || drop.FixedDrop.Count == 0 ||
                drop.SubDrops.Count != 0 || drop.DropGroupID.Count != 0 || !state.ClaimedLevels.Add(row.ID))
                throw new RuleViolation(Code.EnmTextTaskStepFailed);
            foreach (var item in drop.FixedDrop)
            {
                var (id, amount) = Item(item.ToStringUtf8(), '=');
                Grant(ctx, id, amount, EnmItemReason.EnmItemChangePlayerLevelReward);
            }
            response.ClaimedLevels.Add(row.ID);
        }
        Resolve(ctx);
        OfferChanges(ctx, before);
        return response;
    }
}
