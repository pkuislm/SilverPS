using Pb.Network;
using SilverPalace.Game.Systems;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterEquipment(EquipmentService equipment)
    {
        Gameplay<CS_Equipment_Data, SC_Equipment_Data>(
            Cmd.CsEquipmentData, Cmd.ScEquipmentData, false,
            equipment.GetEquipmentData, (r, e) => new() { Result = e, PageCur = Math.Max(1u, r.Page), PageMax = 1 });
        Gameplay<CS_Equipment_Wear, SC_Equipment_Wear>(
            Cmd.CsEquipmentWear, Cmd.ScEquipmentWear, true,
            equipment.Wear, (r, e) => new() { Result = e, Uid = r.Uid, OwnerUid = r.OwnerUid });
        Gameplay<CS_Equipment_UnWear, SC_Equipment_UnWear>(
            Cmd.CsEquipmentUnwear, Cmd.ScEquipmentUnwear, true,
            equipment.Unwear, (r, e) => new() { Result = e, Uid = r.Uid, OwnerUid = r.OwnerUid });
        Gameplay<CS_Equipment_Lock, SC_Equipment_Lock>(
            Cmd.CsEquipmentLock, Cmd.ScEquipmentLock, true,
            equipment.Lock, (r, e) => new() { Result = e, Uid = r.Uid, LockState = r.LockState });
        Gameplay<CS_Equipment_Decompose_Req, SC_Equipment_Decompose_Rsp>(
            Cmd.CsEquipmentDecomposeReq, Cmd.ScEquipmentDecomposeRsp, true,
            equipment.DecomposeEquipments, (_, e) => new() { Result = e });
        Gameplay<CS_Equipment_Refine_Req, SC_Equipment_Refine_Rsp>(
            Cmd.CsEquipmentRefineReq, Cmd.ScEquipmentRefineRsp, true,
            equipment.Refine, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Equipment_Enchant_Req, SC_Equipment_Enchant_Rsp>(
            Cmd.CsEquipmentEnchantReq, Cmd.ScEquipmentEnchantRsp, true,
            equipment.Enchant, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Equipment_Enchant_Confirm_Req, SC_Equipment_Enchant_Confirm_Rsp>(
            Cmd.CsEquipmentEnchantConfirmReq, Cmd.ScEquipmentEnchantConfirmRsp, true,
            equipment.EnchantConfirm, (r, e) => new() { Result = e, Uid = r.Uid });

        // Compose & Decompose & Item Use
        Gameplay<CS_Compose_Get_Recipes, SC_Compose_Get_Recipes>(
            Cmd.CsComposeGetRecipes, Cmd.ScComposeGetRecipes, false,
            (ctx, _) => equipment.GetComposeRecipes(ctx), (_, e) => new() { Result = e });
        Gameplay<CS_Compose_Execute, SC_Compose_Execute>(
            Cmd.CsComposeExecute, Cmd.ScComposeExecute, true,
            equipment.ExecuteCompose, (r, e) => new() { Result = e, RecipeId = r.RecipeId });
        Gameplay<CS_Decompose_Item, SC_Decompose_Item>(
            Cmd.CsDecomposeItem, Cmd.ScDecomposeItem, true,
            equipment.DecomposeItems, (_, e) => new() { Result = e });
        Gameplay<CS_Item_Use_Count, SC_Item_Use_Count>(
            Cmd.CsItemUseCount, Cmd.ScItemUseCount, true,
            equipment.UseItemCount, (r, e) => new() { Result = e, ItemId = r.ItemId });
    }
}
