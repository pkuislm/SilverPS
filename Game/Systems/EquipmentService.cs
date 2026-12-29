using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Systems;

public sealed class EquipmentService
{
    private const int PageSize = 200;
    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly MotiveService _motives;
    private readonly HashSet<uint> _equipmentIds = [];

    public EquipmentService(ITableManager tables, DropService drops, MotiveService motives)
    {
        _tables = tables;
        _drops = drops;
        _motives = motives;

        if (tables.TryGet("P_EquipmentTable", out _))
            foreach (var r in tables.Rows<P_EquipmentTable>()) _equipmentIds.Add(r.ID);
        if (tables.TryGet("P_MainEquipmentTable", out _))
            foreach (var r in tables.Rows<P_MainEquipmentTable>()) _equipmentIds.Add(r.ID);
        if (tables.TryGet("P_SubEquipmentTable", out _))
            foreach (var r in tables.Rows<P_SubEquipmentTable>()) _equipmentIds.Add(r.ID);
    }

    public bool IsEquipment(uint itemId) => _equipmentIds.Contains(itemId);

    public bool TryGrant(GameplayContext ctx, uint itemId, long count, EnmItemReason reason)
    {
        if (!_equipmentIds.Contains(itemId) || count <= 0) return false;
        var added = new List<CmdEquipmentData>();
        for (var i = 0L; i < count; i++)
        {
            var uid = ctx.State.NextEquipmentUid++;
            var eq = new SavedEquipment { Uid = uid, Tid = itemId };
            ctx.State.Equipments[uid] = eq;
            added.Add(ToProto(eq));
        }
        ctx.Notify(Cmd.ScEquipmentAddNtf, new SC_Equipment_Add_Ntf { Data = { added } });
        return true;
    }

    private static CmdEquipmentData ToProto(SavedEquipment eq)
    {
        var proto = new CmdEquipmentData
        {
            Tid = eq.Tid,
            Uid = eq.Uid,
            OwnerUid = eq.OwnerCharUid,
            IsLock = eq.IsLock,
            RefineLevelArray = { eq.RefineLevels }
        };
        if (eq.EnchantAttrId != 0)
        {
            proto.EnchantData = new CmdEquipmentEnchantData
            {
                Slots =
                {
                    new CmdEquipmentEnchantSlot
                    {
                        Id = eq.EnchantAttrId,
                        Level = Math.Max(1u, eq.EnchantLevel)
                    }
                }
            };
        }
        return proto;
    }

    public SC_Equipment_Data GetEquipmentData(GameplayContext ctx, CS_Equipment_Data req)
    {
        var all = ctx.State.Equipments.Values.OrderBy(static e => e.Uid).ToList();
        var pageMax = Math.Max(1u, (uint)((all.Count + PageSize - 1) / PageSize));
        var pageCur = Math.Clamp(req.Page == 0 ? 1u : req.Page, 1u, pageMax);
        var rsp = new SC_Equipment_Data { Result = 0, PageCur = pageCur, PageMax = pageMax };
        foreach (var eq in all.Skip((int)(pageCur - 1) * PageSize).Take(PageSize))
            rsp.Data.Add(ToProto(eq));
        return rsp;
    }

    public SC_Equipment_Wear Wear(GameplayContext ctx, CS_Equipment_Wear req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        var otherOwner = eq.OwnerCharUid;
        eq.OwnerCharUid = req.OwnerUid;
        return new SC_Equipment_Wear
        {
            Result = 0,
            Uid = req.Uid,
            OwnerUid = req.OwnerUid,
            OtherOwnerUid = otherOwner
        };
    }

    public SC_Equipment_UnWear Unwear(GameplayContext ctx, CS_Equipment_UnWear req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        eq.OwnerCharUid = 0;
        return new SC_Equipment_UnWear { Result = 0, Uid = req.Uid, OwnerUid = req.OwnerUid };
    }

    public SC_Equipment_Lock Lock(GameplayContext ctx, CS_Equipment_Lock req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        eq.IsLock = req.LockState;
        return new SC_Equipment_Lock { Result = 0, Uid = req.Uid, LockState = req.LockState };
    }

    public SC_Equipment_Decompose_Rsp DecomposeEquipments(GameplayContext ctx, CS_Equipment_Decompose_Req req)
    {
        var removed = new List<ulong>();
        var recycled = new Dictionary<uint, uint>();
        foreach (var uid in req.Uids)
        {
            if (!ctx.State.Equipments.TryGetValue(uid, out var eq) || eq.IsLock || eq.OwnerCharUid != 0) continue;
            ctx.State.Equipments.Remove(uid);
            removed.Add(uid);
            if (_tables.TryGet<P_SubEquipmentTable>(eq.Tid, out var sub) && sub.DecomposeItems.Count > 0)
            {
                foreach (var (itemId, cnt) in ProgressionSystemsService.ParseItemPairs(sub.DecomposeItems))
                {
                    _drops.GrantItem(ctx, itemId, cnt, EnmItemReason.EnmItemChangeDecomposeEquips);
                    recycled[itemId] = recycled.GetValueOrDefault(itemId) + cnt;
                }
            }
        }
        if (removed.Count > 0)
            ctx.Notify(Cmd.ScEquipmentRemoveNtf, new SC_Equipment_Remove_Ntf { Uids = { removed } });
        var rsp = new SC_Equipment_Decompose_Rsp { Result = 0 };
        foreach (var (itemId, cnt) in recycled)
            rsp.RecycleItems.Add(new ItemIdCount { ItemId = itemId, Count = cnt });
        return rsp;
    }

    public SC_Equipment_Refine_Rsp Refine(GameplayContext ctx, CS_Equipment_Refine_Req req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        if (eq.RefineLevels.Count == 0) eq.RefineLevels.Add(1);
        else eq.RefineLevels[0]++;
        var removed = new List<ulong>();
        foreach (var cid in req.CostEquipUidList)
            if (ctx.State.Equipments.Remove(cid)) removed.Add(cid);
        if (removed.Count > 0)
            ctx.Notify(Cmd.ScEquipmentRemoveNtf, new SC_Equipment_Remove_Ntf { Uids = { removed } });
        ctx.State.EquipRefineCount++;
        return new SC_Equipment_Refine_Rsp
        {
            Result = 0,
            Uid = req.Uid,
            RefineLevelArray = { eq.RefineLevels }
        };
    }

    public SC_Equipment_Enchant_Rsp Enchant(GameplayContext ctx, CS_Equipment_Enchant_Req req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        eq.PendingEnchantAttrId = eq.EnchantAttrId == 0 ? 1u : eq.EnchantAttrId;
        eq.PendingEnchantLevel = eq.EnchantLevel + 1;
        ctx.State.EquipEnchantCount++;
        return new SC_Equipment_Enchant_Rsp
        {
            Result = 0,
            Uid = req.Uid,
            TotalEnchantCount = (uint)ctx.State.EquipEnchantCount,
            Candidate = eq.PendingEnchantAttrId,
            Upgrade = new CmdOneEquipmentEnchant
            {
                EnchantIndex = 0,
                EnchantId = eq.PendingEnchantAttrId,
                EnchantLevel = eq.PendingEnchantLevel
            }
        };
    }

    public SC_Equipment_Enchant_Confirm_Rsp EnchantConfirm(GameplayContext ctx, CS_Equipment_Enchant_Confirm_Req req)
    {
        if (!ctx.State.Equipments.TryGetValue(req.Uid, out var eq))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        if (eq.PendingEnchantAttrId != 0)
        {
            eq.EnchantAttrId = eq.PendingEnchantAttrId;
            eq.EnchantLevel = eq.PendingEnchantLevel;
            eq.PendingEnchantAttrId = 0;
            eq.PendingEnchantLevel = 0;
        }
        return new SC_Equipment_Enchant_Confirm_Rsp
        {
            Result = 0,
            Uid = req.Uid,
            Enchant = new CmdOneEquipmentEnchant
            {
                EnchantIndex = req.EnchantIndex,
                EnchantId = eq.EnchantAttrId,
                EnchantLevel = eq.EnchantLevel
            }
        };
    }

    public SC_Compose_Get_Recipes GetComposeRecipes(GameplayContext ctx)
    {
        var rsp = new SC_Compose_Get_Recipes { Result = 0 };
        if (_tables.TryGet("P_ItemComposeRecipeTable", out _))
        {
            foreach (var r in _tables.Rows<P_ItemComposeRecipeTable>().OrderBy(static r => r.ID))
                if (r.IsDefaultUnlock || !r.LockHidden || ctx.State.UnlockedRecipes.Contains(r.ID))
                    rsp.RecipeIds.Add(r.ID);
        }
        return rsp;
    }

    public SC_Compose_Execute ExecuteCompose(GameplayContext ctx, CS_Compose_Execute req)
    {
        if (!_tables.TryGet<P_ItemComposeRecipeTable>(req.RecipeId, out var recipe))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        var times = Math.Max(1u, req.ComposeTimes);
        if (recipe.MoneyCostCount > 0)
        {
            var moneyCost = (long)recipe.MoneyCostCount * times;
            if (ctx.Count(1u) >= moneyCost)
                ctx.Change(1u, -moneyCost, (int)EnmItemReason.EnmItemChangeCompose);
        }
        foreach (var group in req.ConsumeGroups)
        {
            foreach (var item in group.Items)
            {
                if (item.ItemId == 0 || item.Count == 0) continue;
                ctx.Change(item.ItemId, -(long)item.Count, (int)EnmItemReason.EnmItemChangeCompose);
            }
        }
        var produced = new List<ItemIdCount>();
        if (recipe.ResultItemID != 0)
        {
            _drops.GrantItem(ctx, recipe.ResultItemID, times, EnmItemReason.EnmItemChangeCompose);
            produced.Add(new ItemIdCount { ItemId = recipe.ResultItemID, Count = times });
        }
        ctx.State.ComposeCount += times;
        return new SC_Compose_Execute
        {
            Result = 0,
            RecipeId = req.RecipeId,
            ComposeTimes = times,
            ConsumeGroups = { req.ConsumeGroups },
            ProducedItems = { produced }
        };
    }

    public SC_Decompose_Item DecomposeItems(GameplayContext ctx, CS_Decompose_Item req)
    {
        var rsp = new SC_Decompose_Item { Result = 0 };
        foreach (var item in req.Items)
        {
            if (item.ItemId == 0 || item.Count == 0) continue;
            ctx.Change(item.ItemId, -(long)item.Count, (int)EnmItemReason.EnmItemChangeDecomposeItems);
        }
        return rsp;
    }

    public SC_Item_Use_Count UseItemCount(GameplayContext ctx, CS_Item_Use_Count req)
    {
        var count = Math.Max(1u, req.ItemNum);
        ctx.Change(req.ItemId, -(long)count, 0);
        return new SC_Item_Use_Count
        {
            Result = 0,
            ItemId = req.ItemId,
            Success = count,
            Total = count
        };
    }
}
