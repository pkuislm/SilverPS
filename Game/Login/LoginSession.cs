using SilverPalace.Game.Player;
using SilverPalace.Game.World;

namespace SilverPalace.Game.Login;

// One instance per accepted connection. SilverGateway awaits each command before reading the next.
public sealed class LoginSession(ulong connectionId, WorldSessions world) : IDisposable
{
    public ulong ConnectionId { get; } = connectionId;
    public string? Account { get; internal set; }
    public long? RoleId { get; internal set; }
    public OnlinePlayer? Player { get; internal set; }

    public void Touch()
    {
        if (Player is { } player) world.Touch(player.Id, player.SessionId);
    }

    public void TryTouch()
    {
        if (Player is { } player) world.TryTouch(player.Id, player.SessionId);
    }

    public void Dispose()
    {
        if (Player is { } player) world.Leave(player.Id, player.SessionId);
        Player = null;
        Account = null;
        RoleId = null;
    }
}
