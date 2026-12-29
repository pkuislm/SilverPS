using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using Code = Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Quests;

public sealed record MealBuff(int AttachTime, int LeftBattle)
{
    public PBBuffData Data(uint id) => new()
    {
        Id = id, AttachTime = AttachTime, LeftTime = -1, LeftBattle = LeftBattle
    };
}

public sealed partial class QuestService
{
    private P_ShopTable Shop(int shopId)
    {
        if (shopId <= 0 || !tables.TryGet<P_ShopTable>((uint)shopId, out var row))
            throw new RuleViolation(Code.EnmTextShopNotExsit);
        return row;
    }

    private (QuestProgress Task, QuestStep Step, QuestAction Action)? PendingMeal(GameplayContext ctx, uint shop)
    {
        foreach (var task in ctx.State.Quests.Active.Where(t => t.Activated))
        {
            var step = _config.Step(task);
            var action = step.Actions.FirstOrDefault(a =>
                a.Server == 52 && a.Argument == shop && (a.World == 0 || a.World == ctx.Map?.WorldId) &&
                task.Actions.GetValueOrDefault(a.Id) < a.Max);
            if (action != null) return (task, step, action);
        }
        return null;
    }

    private IEnumerable<ShopGoodsInfo> BuildShopGoods(GameplayContext ctx, P_ShopTable shop)
    {
        if (shop.Type == 1)
        {
            var available = PendingMeal(ctx, shop.ID) != null;
            return tables.Rows<P_ShopBuffTable>().Where(g => shop.GoodsGroupArray.Contains(g.Group))
                .OrderBy(g => g.Priority)
                .Select(row => new ShopGoodsInfo
                {
                    Id = row.ID, MoneyId = row.CostID, MoneyNum = row.CostNum, PrecondMet = available
                });
        }
        if (shop.Type == 2)
        {
            return tables.Rows<P_ShopGoodsTable>().Where(g => shop.GoodsGroupArray.Contains(g.Group))
                .OrderBy(g => g.ID)
                .Select(row => new ShopGoodsInfo
                {
                    Id = row.ID, MoneyId = row.CostID, MoneyNum = row.CostNum
                });
        }
        return [];
    }

    // The client requests the menu again after receiving the successful purchase response.
    public SC_Shop_Goods CafeMenu(GameplayContext ctx, CS_Shop_Goods req)
    {
        var shop = Shop(req.ShopId);
        return new SC_Shop_Goods { ShopId = req.ShopId, Goods = { BuildShopGoods(ctx, shop) } };
    }

    public SC_Multi_Shop_Goods MultiShopGoods(GameplayContext ctx, CS_Multi_Shop_Goods req)
    {
        var result = new SC_Multi_Shop_Goods();
        foreach (var id in req.ShopIds)
        {
            if (id > 0 && tables.TryGet<P_ShopTable>((uint)id, out var shop))
                result.ShopInfos.Add(new ShopInfo { ShopId = id, Goods = { BuildShopGoods(ctx, shop) } });
        }
        return result;
    }

    public SC_Shop_Buy OrderMeal(GameplayContext ctx, CS_Shop_Buy req)
    {
        var shop = Shop(req.ShopId);
        if (shop.Type == 2) return BuyGoods(ctx, shop, req);
        if (shop.ID != 202) throw new RuleViolation(Code.EnmTextShopNotExsit);
        if (shop.Type != 1) throw new RuleViolation(Code.EnmTextShopInvalidType);
        if (req.Goods.Count == 0 || req.Goods.Count > shop.GoodsGroupArray.Count)
            throw new RuleViolation(Code.EnmTextShopInvalidBoughtNum);

        // Only a pending café objective allows an order. A replay must not charge another meal.
        var (task, step, action) = PendingMeal(ctx, shop.ID)
            ?? throw new RuleViolation(Code.EnmTextShopGoodsPrecondNotMet);

        var groups = new HashSet<uint>();
        var effects = new List<P_OutsideBuffTable>();
        long total = 0;
        foreach (var line in req.Goods)
        {
            if (!tables.TryGet<P_ShopBuffTable>(line.Id, out var good) || !shop.GoodsGroupArray.Contains(good.Group))
                throw new RuleViolation(Code.EnmTextShopGoodsNotExsit);
            if (line.Num != 1 || !groups.Add(good.Group)) throw new RuleViolation(Code.EnmTextShopInvalidBoughtNum);
            if (good.CostID != 1 || good.CostNum == 0) throw new RuleViolation(Code.EnmTextShopGoodsPayTypeError);
            total += good.CostNum;
            if (!tables.TryGet<P_ItemTable>(good.ItemID, out var item) || !item.AutoUse || item.Param.Count != 1 ||
                !tables.TryGet<P_ItemEffectTable>(item.Param[0], out var effect) || effect.Satiety != 0)
                throw new RuleViolation(Code.EnmTextBuffInvalid);
            foreach (var id in effect.BuffList)
            {
                if (!tables.TryGet<P_OutsideBuffTable>(id, out var buff))
                    throw new RuleViolation(Code.EnmTextBuffInvalid);
                // Instant healing has no remaining duration. Characters currently start at full health.
                if (buff.EffectType == 3) continue;
                if (buff.EffectType != 2 || buff.DurationBattle < 1)
                    throw new RuleViolation(Code.EnmTextBuffInvalid);
                effects.Add(buff);
            }
        }
        if (ctx.Count(1) < total) throw new RuleViolation(Code.EnmTextMoneyNotEnough);

        var before = Pending(ctx.State);
        ctx.Change(1, -total, (int)EnmItemReason.EnmItemChangeShopBuy);
        var attached = checked((int)clock.GetUtcNow().ToUnixTimeSeconds());
        foreach (var buff in effects)
        {
            var active = new MealBuff(attached, buff.DurationBattle);
            ctx.State.MealBuffs[buff.ID] = active;
            ctx.Notify(Cmd.ScBuffAdd, new SC_Buff_Add { Data = active.Data(buff.ID) });
        }
        Record(ctx, task, step, action, action.Max);
        Resolve(ctx);
        OfferChanges(ctx, before);
        return new() { ShopId = req.ShopId, Goods = { req.Goods } };
    }

    private SC_Shop_Buy BuyGoods(GameplayContext ctx, P_ShopTable shop, CS_Shop_Buy req)
    {
        if (req.Goods.Count == 0) throw new RuleViolation(Code.EnmTextShopInvalidBoughtNum);
        var costs = new Dictionary<uint, long>();
        var grants = new List<(uint ItemId, long Count)>();
        foreach (var line in req.Goods)
        {
            if (!tables.TryGet<P_ShopGoodsTable>(line.Id, out var good) || !shop.GoodsGroupArray.Contains(good.Group))
                throw new RuleViolation(Code.EnmTextShopGoodsNotExsit);
            if (line.Num == 0 || (good.LimitNum > 0 && line.Num > (uint)good.LimitNum))
                throw new RuleViolation(Code.EnmTextShopInvalidBoughtNum);
            if (good.CostID != 0 && good.CostNum > 0)
                costs[good.CostID] = checked(costs.GetValueOrDefault(good.CostID) + (long)good.CostNum * line.Num);
            if (good.ItemID != 0 && good.ItemNum > 0)
                grants.Add((good.ItemID, checked((long)good.ItemNum * line.Num)));
        }
        foreach (var (costId, needed) in costs)
            if (ctx.Count(costId) < needed) throw new RuleViolation(Code.EnmTextMoneyNotEnough);
        var before = Pending(ctx.State);
        foreach (var (costId, needed) in costs)
            ctx.Change(costId, -needed, (int)EnmItemReason.EnmItemChangeShopBuy);
        foreach (var (itemId, count) in grants)
        {
            if (characters.UnlockItem(ctx, itemId, (uint)count, EnmItemReason.EnmItemChangeShopBuy)) continue;
            if (motives.TryGrant(ctx, itemId, (uint)count)) continue;
            ctx.Change(itemId, count, (int)EnmItemReason.EnmItemChangeShopBuy);
        }
        Resolve(ctx);
        OfferChanges(ctx, before);
        return new() { ShopId = req.ShopId, Goods = { req.Goods } };
    }

    public SC_Buff_Sync MealEffects(GameplayContext ctx, CS_Buff_Sync req) => new()
    {
        Data = { ctx.State.MealBuffs.Select(pair => pair.Value.Data(pair.Key)) }
    };
}
