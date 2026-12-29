using Pb.Resource;

namespace SilverPalace.Resource;

// These fields are optional in the resource, but required by inventory rules and the catalog endpoint.
internal static class ItemTable
{
    public static void Validate(P_ItemTable_ARRAY table)
    {
        if (table.Items.Count == 0) throw new InvalidDataException("P_ItemTable is empty.");
        var ids = new HashSet<uint>(table.Items.Count);
        foreach (var item in table.Items)
        {
            if (!item.HasID || !item.HasHoldLimit || !item.HasRare)
                throw new InvalidDataException($"Incomplete item {item.ID} in P_ItemTable.");
            if (!ids.Add(item.ID))
                throw new InvalidDataException($"Duplicate item ID {item.ID} in P_ItemTable.");
        }
    }
}
