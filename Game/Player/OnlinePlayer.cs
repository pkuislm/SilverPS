using SilverPalace.Game.World;
using SilverPalace.Game.Teams;
using SilverPalace.Game.Quests;

namespace SilverPalace.Game.Player;

internal sealed record SettledDungeonRun(ulong DungeonId, ulong PlayId, Pb.Network.SC_Dungeons_Finish Response);

// Only accessed from the role's dispatcher partition while processing a command.
public sealed class OnlinePlayer(RoleProfile profile, Guid sessionId, ulong loginId)
{
    private volatile bool _hasDirtyLiveSync;

    public RoleProfile Profile { get; internal set; } = profile;
    public long Id => Profile.Id;
    public Guid SessionId { get; } = sessionId;
    public ulong LoginId { get; } = loginId;
    public MapEntry? PendingMap { get; internal set; }
    public MapEntry? CurrentMap { get; internal set; }
    public TeamSession TeamSession { get; internal set; } = new();
    public QuestSession QuestSession { get; } = new();
    public ulong ActiveBattleUid { get; internal set; }
    internal SettledDungeonRun? SettledDungeonFinish { get; set; }
    public ReturnPoint? LastWorldLocation { get; internal set; }
    public uint? LastSyncedMemberSlot { get; internal set; }
    public bool HasDirtyLiveSync
    {
        get => _hasDirtyLiveSync;
        internal set => _hasDirtyLiveSync = value;
    }

    public void RecordLocationSync(ulong mapId, int worldType, int x, int y, int z, uint usingMemberSlot)
    {
        if (worldType == 1 && (CurrentMap is null || CurrentMap.Id == mapId))
        {
            LastWorldLocation = new ReturnPoint(mapId, [x, y, z], []);
            HasDirtyLiveSync = true;
        }
        if (usingMemberSlot is >= 1 and <= 4 && TeamSession.Active is null)
        {
            LastSyncedMemberSlot = usingMemberSlot;
            HasDirtyLiveSync = true;
        }
    }
}
