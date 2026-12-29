using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterBalatro(BalatroService balatro)
    {
        Gameplay<CS_Balatro_Query_Req, SC_Balatro_Query_Rsp>(
            Cmd.CsBalatroQueryReq, Cmd.ScBalatroQueryRsp, false,
            (ctx, _) => balatro.Query(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_Start_Req, SC_Balatro_Start_Rsp>(
            Cmd.CsBalatroStartReq, Cmd.ScBalatroStartRsp, true,
            balatro.Start, (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_BlindStart_Req, SC_Balatro_BlindStart_Rsp>(
            Cmd.CsBalatroBlindStartReq, Cmd.ScBalatroBlindStartRsp, true,
            balatro.BlindStart, (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_BlindEnd_Req, SC_Balatro_BlindEnd_Rsp>(
            Cmd.CsBalatroBlindEndReq, Cmd.ScBalatroBlindEndRsp, true,
            balatro.BlindEnd, (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_ShopBuy_Req, SC_Balatro_ShopBuy_Rsp>(
            Cmd.CsBalatroShopBuyReq, Cmd.ScBalatroShopBuyRsp, true,
            (ctx, _) => balatro.ShopBuy(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_ShopRefresh_Req, SC_Balatro_ShopRefresh_Rsp>(
            Cmd.CsBalatroShopRefreshReq, Cmd.ScBalatroShopRefreshRsp, true,
            (ctx, _) => balatro.ShopRefresh(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_UseItem_Req, SC_Balatro_UseItem_Rsp>(
            Cmd.CsBalatroUseItemReq, Cmd.ScBalatroUseItemRsp, true,
            (ctx, _) => balatro.UseItem(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_SellItem_Req, SC_Balatro_SellItem_Rsp>(
            Cmd.CsBalatroSellItemReq, Cmd.ScBalatroSellItemRsp, true,
            (ctx, _) => balatro.SellItem(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_Quit_Req, SC_Balatro_Quit_Rsp>(
            Cmd.CsBalatroQuitReq, Cmd.ScBalatroQuitRsp, true,
            (ctx, _) => balatro.Quit(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_End_Req, SC_Balatro_End_Rsp>(
            Cmd.CsBalatroEndReq, Cmd.ScBalatroEndRsp, true,
            balatro.End, (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_SyncSnapshot_Req, SC_Balatro_SyncSnapshot_Rsp>(
            Cmd.CsBalatroSyncSnapshotReq, Cmd.ScBalatroSyncSnapshotRsp, true,
            balatro.SyncSnapshot, (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_HellContinue_Req, SC_Balatro_HellContinue_Rsp>(
            Cmd.CsBalatroHellContinueReq, Cmd.ScBalatroHellContinueRsp, true,
            (ctx, _) => balatro.HellContinue(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Balatro_ShopSyncInventory_Req, SC_Balatro_ShopSyncInventory_Rsp>(
            Cmd.CsBalatroShopSyncInventoryReq, Cmd.ScBalatroShopSyncInventoryRsp, true,
            (ctx, _) => balatro.SyncInventory(ctx), (_, e) => new() { Result = e });
    }
}
