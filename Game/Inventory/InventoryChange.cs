using Pb.Resource;
using SilverPalace.Resource;

namespace SilverPalace.Game.Inventory;

public sealed record InventoryChange(Guid OperationId, uint ItemId, int Delta, long ExpectedRevision)
{
    public void Validate()
    {
        if (OperationId == Guid.Empty || Delta == 0 || ExpectedRevision < 0)
            throw new RuleViolation("invalid_change");
    }

    // The store calls this only after checking for a previous receipt and validating the revision.
    internal long ApplyTo(long current, TableManager tables)
    {
        if (!tables.TryGet<P_ItemTable>(ItemId, out var item)) throw new RuleViolation("unknown_item");
        long updated = checked(current + Delta);
        if (updated < 0) throw new RuleViolation("insufficient_items");
        // A configured limit of zero means unspecified in the development rules.
        if (updated > (item.HoldLimit == 0 ? uint.MaxValue : item.HoldLimit)) throw new RuleViolation("hold_limit");
        return updated;
    }
}

public sealed record Receipt(Guid OperationId, uint ItemId, long Quantity, long Revision, bool Replayed);
