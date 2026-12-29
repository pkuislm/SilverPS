using Pb.Network;
using SilverPalace.Game.Quests;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterShop(QuestService quests)
    {
        Gameplay<CS_Shop_Goods, SC_Shop_Goods>(Cmd.CsShopGoods, Cmd.ScShopGoods, false,
            quests.CafeMenu, (r, e) => new() { Result = e, ShopId = r.ShopId });
        Gameplay<CS_Multi_Shop_Goods, SC_Multi_Shop_Goods>(Cmd.CsMultiShopGoods, Cmd.ScMultiShopGoods, false,
            quests.MultiShopGoods, (_, e) => new() { Result = e });
        Gameplay<CS_Shop_Buy, SC_Shop_Buy>(Cmd.CsShopBuy, Cmd.ScShopBuy, true,
            quests.OrderMeal, (r, e) => new() { Result = e, ShopId = r.ShopId });
        Gameplay<CS_Buff_Sync, SC_Buff_Sync>(Cmd.CsBuffSync, Cmd.ScBuffSync, false,
            quests.MealEffects, (_, e) => new() { Result = e });
    }
}
