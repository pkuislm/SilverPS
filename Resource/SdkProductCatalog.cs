using System.Globalization;
using Pb.Resource;

namespace SilverPalace.Resource;

public sealed record SdkProductDefinition(
    uint GoodsId,
    uint ChargeType,
    uint SubId,
    string SkuType,
    string Currency,
    string Price,
    string ShowPrice,
    string IntegerPriceText);

public sealed class SdkProductCatalog
{
    private const int DefaultVersion = 10;

    // Canonical CN catalog prices verified against official queryAllProducts ([168]) and SC_Charge_Goods_List (PKT #119).
    private static readonly IReadOnlyDictionary<uint, (uint ChargeType, uint SubId, decimal Price)> OfficialGoods =
        new Dictionary<uint, (uint, uint, decimal)>
        {
            [100001] = (2, 1001, 6m),
            [100002] = (2, 1002, 30m),
            [100003] = (2, 1003, 98m),
            [100004] = (2, 1004, 198m),
            [100005] = (2, 1005, 328m),
            [100006] = (2, 1006, 648m),
            [210001] = (3, 11001, 98m),
            [210002] = (3, 11002, 98m),
            [210003] = (3, 11008, 98m),
            [210004] = (3, 11009, 98m),
            [300001] = (5, 2001, 30m),
            [300002] = (6, 3001, 68m),
            [300003] = (6, 3002, 128m),
            [300004] = (6, 3003, 78m),
            [400001] = (7, 1001, 6m),
        };

    private static readonly IReadOnlyDictionary<uint, decimal> TierPrices = new Dictionary<uint, decimal>
    {
        [1] = 6m,
        [2] = 12m,
        [3] = 18m,
        [4] = 30m,
        [5] = 68m,
        [6] = 78m,
        [7] = 98m,
        [8] = 128m,
        [9] = 198m,
        [10] = 328m,
        [11] = 648m,
    };

    private readonly IReadOnlyList<SdkProductDefinition> _all;
    private readonly IReadOnlyDictionary<uint, SdkProductDefinition> _byId;

    public SdkProductCatalog(ITableManager? tables = null)
    {
        var map = new Dictionary<uint, SdkProductDefinition>();
        foreach (var (id, info) in OfficialGoods)
            map[id] = Create(id, info.ChargeType, info.SubId, info.Price);

        if (tables is not null && tables.TryGet("P_ChargeTable", out _))
        {
            foreach (var row in tables.Rows<P_ChargeTable>())
            {
                if (map.ContainsKey(row.ID)) continue;
                var price = TierPrices.GetValueOrDefault(row.PriceTier, 6m);
                map[row.ID] = Create(row.ID, checked((uint)Math.Max(0, row.ChargeType)), row.SubID, price);
            }
        }

        _all = map.Values.OrderBy(static p => p.GoodsId).ToArray();
        _byId = map;
    }

    public int Version => DefaultVersion;

    public IReadOnlyList<SdkProductDefinition> GetAll() => _all;

    public bool TryGet(uint goodsId, out SdkProductDefinition product) =>
        _byId.TryGetValue(goodsId, out product!);

    public bool TryGet(string? goodsId, out SdkProductDefinition product)
    {
        if (uint.TryParse(goodsId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return _byId.TryGetValue(id, out product!);
        product = null!;
        return false;
    }

    private static SdkProductDefinition Create(uint goodsId, uint chargeType, uint subId, decimal price)
    {
        var formatted = price.ToString("0.00", CultureInfo.InvariantCulture);
        var integer = decimal.Truncate(price).ToString("0", CultureInfo.InvariantCulture);
        return new SdkProductDefinition(
            GoodsId: goodsId,
            ChargeType: chargeType,
            SubId: subId,
            SkuType: "comsubables",
            Currency: "CNY",
            Price: formatted,
            ShowPrice: $"￥{formatted}",
            IntegerPriceText: integer);
    }
}
