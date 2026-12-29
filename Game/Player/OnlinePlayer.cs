using SilverPalace.Game.World;
using SilverPalace.Game.Teams;
using SilverPalace.Game.Quests;

namespace SilverPalace.Game.Player;

// Only accessed from the role's dispatcher partition while processing a command.
public sealed class OnlinePlayer(RoleProfile profile, Guid sessionId, ulong loginId)
{
    public RoleProfile Profile { get; internal set; } = profile;
    public long Id => Profile.Id;
    public Guid SessionId { get; } = sessionId;
    public ulong LoginId { get; } = loginId;
    public MapEntry? PendingMap { get; internal set; }
    public MapEntry? CurrentMap { get; internal set; }
    public TeamSession TeamSession { get; internal set; } = new();
    public QuestSession QuestSession { get; } = new();
    public ulong ActiveBattleUid { get; internal set; }
}
