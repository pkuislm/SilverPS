using SilverPalace.Game.Inventory;

namespace SilverPalace.Game.Player;

public interface IPlayerStore
{
    PlayerView Load(long playerId, bool create);
    // Atomically validate revision, apply a business rule and remember its receipt.
    // Replays must be detected before checking the current revision.
    Receipt Apply(long playerId, InventoryChange request, Func<long, long> changeQuantity);
}
