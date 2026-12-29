using SilverPalace.Game.Inventory;
using SilverPalace.Game.World;
using SilverPalace.Resource;

namespace SilverPalace.Game.Player;

public sealed record PlayerView(long PlayerId, long Revision, IReadOnlyDictionary<uint, long> Inventory);
public sealed record PositionUpdate(Guid SessionId, long Sequence, double X, double Y, double Z);
public sealed record JoinedPlayer(PlayerView Player, WorldView Session);

public sealed class PlayerService(
    PlayerDispatcher dispatcher, IPlayerStore store, TableManager tables, WorldSessions world)
{
    public Task<JoinedPlayer> Join(long playerId) => dispatcher.Run(playerId, () =>
        new JoinedPlayer(store.Load(playerId, create: true), world.Join(playerId)));

    public Task<PlayerView> Inspect(long playerId) =>
        dispatcher.Run(playerId, () => store.Load(playerId, create: false));

    public Task<WorldView> Move(long playerId, PositionUpdate update) => dispatcher.Run(playerId, () =>
        world.Move(playerId, update.SessionId, update.Sequence, update.X, update.Y, update.Z));

    public Task<bool> Leave(long playerId, Guid sessionId) =>
        dispatcher.Run(playerId, () => world.Leave(playerId, sessionId));

    // Only for the local development adapter. Gameplay handlers should decide the
    // amount on the server and submit an operation with a stable ID.
    public Task<Receipt> AdjustInventory(long playerId, InventoryChange request) => dispatcher.Run(playerId, () =>
    {
        request.Validate();
        return store.Apply(playerId, request, current => request.ApplyTo(current, tables));
    });
}
