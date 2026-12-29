using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Resource;

namespace SilverPalace.Game.Systems;

public sealed class HouseService
{
    private const uint DefaultGoldItemId = 1;
    private readonly ITableManager _tables;
    private readonly DropService _drops;
    private readonly GlobalEventEvaluator _evaluator;
    private readonly RegionProgressService _regions;
    private readonly TimeProvider _clock;
    private readonly Dictionary<int, uint> _moneyTypeToItem = [];
    private readonly List<P_HouseTable> _houses;
    private readonly Dictionary<uint, P_HouseTable> _houseById = [];
    private readonly Dictionary<(uint GroupId, uint Level), P_HouseLevelTable> _houseLevels = [];

    public HouseService(
        ITableManager tables,
        DropService drops,
        GlobalEventEvaluator evaluator,
        RegionProgressService regions,
        TimeProvider clock)
    {
        _tables = tables;
        _drops = drops;
        _evaluator = evaluator;
        _regions = regions;
        _clock = clock;

        if (tables.TryGet("P_MoneyTable", out _))
        {
            foreach (var row in tables.Rows<P_MoneyTable>())
                if (row.MoneyType != 0 && row.ItemID != 0)
                    _moneyTypeToItem[row.MoneyType] = row.ItemID;
        }

        _houses = tables.TryGet("P_HouseTable", out _)
            ? tables.Rows<P_HouseTable>().OrderBy(static r => r.ID).ToList()
            : [];
        foreach (var h in _houses) _houseById[h.ID] = h;

        if (tables.TryGet("P_HouseLevelTable", out _))
        {
            foreach (var lv in tables.Rows<P_HouseLevelTable>())
                _houseLevels[(lv.GroupID, lv.Level)] = lv;
        }
    }

    private long NowUnix() => Math.Max(0L, _clock.GetUtcNow().ToUnixTimeSeconds());

    private uint ResolveMoneyItem(uint priceMoneyType) =>
        _moneyTypeToItem.TryGetValue((int)priceMoneyType, out var itemId) ? itemId : DefaultGoldItemId;

    private SavedHouseInfo EnsureHouse(GameplayState state, uint houseId)
    {
        if (!state.Houses.TryGetValue(houseId, out var info))
        {
            info = new SavedHouseInfo
            {
                HouseId = houseId,
                State = (int)EnmHouseState.Unlocked,
                Level = 1
            };
            state.Houses[houseId] = info;
        }
        return info;
    }

    private HouseInfo ToProtoHouse(GameplayState state, uint houseId, P_HouseTable? cfg = null)
    {
        cfg ??= _houseById.GetValueOrDefault(houseId);
        state.Houses.TryGetValue(houseId, out var saved);
        var level = Math.Max(1u, saved?.Level ?? 1u);
        var owned = saved?.Owned ?? false;
        var baseIncome = cfg?.BaseIncome ?? 0u;
        if (cfg != null && cfg.LevelGroup != 0 && _houseLevels.TryGetValue((cfg.LevelGroup, level), out var lvCfg) && lvCfg.BaseIncome > 0)
            baseIncome = lvCfg.BaseIncome;
        var info = new HouseInfo
        {
            HouseId = houseId,
            State = owned
                ? EnmHouseState.Purchased
                : (saved != null && saved.State != 0 ? (EnmHouseState)saved.State : EnmHouseState.Unlocked),
            Level = level,
            Income = saved?.Income ?? 0u,
            IncomePerMinute = owned ? baseIncome : 0u,
            IntelPendingIncome = saved?.IntelPendingIncome ?? 0u,
            IntelIncomePerMinute = owned ? Math.Max(1u, baseIncome / 2) : 0u,
            DispatchTime = saved?.DispatchTime ?? 0L,
            LastSettleTime = saved?.LastSettleTime ?? 0L,
            InteriorResidentInfo = new HouseInteriorResidentInfo
            {
                HouseId = houseId,
                ResidentCharUid = { saved?.InteriorResidents ?? [] }
            }
        };
        if (saved != null) info.CharUid.Add(saved.DispatchedChars);
        if (cfg?.Attribute.Count >= 3)
        {
            info.AttrFame = cfg.Attribute[0];
            info.AttrPositive = cfg.Attribute[1];
            info.AttrPassenger = cfg.Attribute[2];
        }
        return info;
    }

    private HouseSysInfo ToProtoSys(GameplayState state)
    {
        var sys = state.HouseSys;
        return new HouseSysInfo
        {
            Level = Math.Max(1u, sys.Level),
            Exp = sys.Exp,
            CurTargetGroup = Math.Max(1u, sys.CurTargetGroup),
            LastClaimTime = sys.LastClaimTime,
            AccIncome = sys.AccIncome,
            CompletedTargetList = { state.ClaimedHouseTargetGroups.Order() }
        };
    }

    public SC_House_Info_Rsp GetHouseInfo(GameplayContext ctx)
    {
        var rsp = new SC_House_Info_Rsp { Result = 0, HouseSysInfo = ToProtoSys(ctx.State) };
        if (_houses.Count > 0)
        {
            foreach (var cfg in _houses)
                rsp.HouseList.Add(ToProtoHouse(ctx.State, cfg.ID, cfg));
        }
        else
        {
            foreach (var id in ctx.State.Houses.Keys.Order())
                rsp.HouseList.Add(ToProtoHouse(ctx.State, id));
        }
        return rsp;
    }

    public SC_Unlock_House_Rsp UnlockHouse(GameplayContext ctx, CS_Unlock_House_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        if (!info.Owned && info.State < (int)EnmHouseState.Unlocked)
            info.State = (int)EnmHouseState.Unlocked;
        return new SC_Unlock_House_Rsp
        {
            Result = 0,
            HouseInfo = ToProtoHouse(ctx.State, req.HouseId)
        };
    }

    public SC_Buy_House_Rsp BuyHouse(GameplayContext ctx, CS_Buy_House_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        if (!info.Owned)
        {
            if (_houseById.TryGetValue(req.HouseId, out var cfg) && cfg.Price > 0)
            {
                var itemId = ResolveMoneyItem(cfg.PriceMoneyType);
                if (ctx.Count(itemId) >= cfg.Price)
                    ctx.Change(itemId, -(long)cfg.Price, (int)EnmItemReason.EnmItemChangeHouseBuy);
            }
            info.Owned = true;
            info.State = (int)EnmHouseState.Purchased;
            info.Level = Math.Max(1u, info.Level);
            info.LastSettleTime = NowUnix();
            ctx.State.HouseInvestCount++;
            ctx.State.HouseSys.Exp += 50;
        }
        return new SC_Buy_House_Rsp
        {
            Result = 0,
            HouseInfo = ToProtoHouse(ctx.State, req.HouseId),
            HouseSysInfo = ToProtoSys(ctx.State)
        };
    }

    public SC_Upgrade_House_Rsp UpgradeHouse(GameplayContext ctx, CS_Upgrade_House_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        info.Owned = true;
        info.State = (int)EnmHouseState.Purchased;
        var nextLevel = info.Level + 1;
        if (_houseById.TryGetValue(req.HouseId, out var cfg) && cfg.LevelGroup != 0 &&
            _houseLevels.TryGetValue((cfg.LevelGroup, info.Level), out var lvCfg) && lvCfg.UpgradeCost > 0)
        {
            var itemId = ResolveMoneyItem(cfg.PriceMoneyType);
            if (ctx.Count(itemId) >= lvCfg.UpgradeCost)
                ctx.Change(itemId, -(long)lvCfg.UpgradeCost, (int)EnmItemReason.EnmItemChangeHouseUpgrade);
        }
        info.Level = nextLevel;
        ctx.State.HouseInvestCount++;
        ctx.State.HouseSys.Exp += 30;
        return new SC_Upgrade_House_Rsp
        {
            Result = 0,
            HouseInfo = ToProtoHouse(ctx.State, req.HouseId),
            HouseSysInfo = ToProtoSys(ctx.State)
        };
    }

    public SC_Claim_House_Income_Rsp ClaimHouseIncome(GameplayContext ctx)
    {
        var now = NowUnix();
        var rsp = new SC_Claim_House_Income_Rsp { Result = 0 };
        ulong totalIncome = 0;
        foreach (var info in ctx.State.Houses.Values)
        {
            if (!info.Owned) continue;
            var gain = info.Income;
            if (gain == 0 && _houseById.TryGetValue(info.HouseId, out var cfg))
            {
                var mins = info.LastSettleTime > 0 ? Math.Min(1440L, Math.Max(1L, (now - info.LastSettleTime) / 60L)) : 1L;
                gain = (uint)Math.Min(uint.MaxValue, cfg.BaseIncome * mins);
            }
            if (gain > 0)
            {
                totalIncome += gain;
                info.Income = 0;
            }
            info.LastSettleTime = now;
            rsp.HouseInfoList.Add(ToProtoHouse(ctx.State, info.HouseId));
        }
        if (totalIncome > 0)
        {
            _drops.GrantItem(ctx, DefaultGoldItemId, (long)totalIncome, EnmItemReason.EnmItemChangeHouseIncome);
            ctx.State.HouseSys.AccIncome += totalIncome;
        }
        ctx.State.HouseSys.LastClaimTime = now;
        ctx.State.HouseIncomeClaimCount++;
        rsp.HouseSysInfo = ToProtoSys(ctx.State);
        return rsp;
    }

    public SC_Dispatch_Character_To_House_Rsp DispatchCharacter(GameplayContext ctx, CS_Dispatch_Character_To_House_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        info.DispatchedChars = req.CharUid.Distinct().ToList();
        info.DispatchTime = NowUnix();
        return new SC_Dispatch_Character_To_House_Rsp
        {
            Result = 0,
            HouseInfo = { ToProtoHouse(ctx.State, req.HouseId) },
            HouseSysInfo = ToProtoSys(ctx.State)
        };
    }

    public SC_Exit_Character_From_House_Rsp ExitCharacter(GameplayContext ctx, CS_Exit_Character_From_House_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        info.DispatchedChars.Clear();
        info.DispatchTime = 0;
        return new SC_Exit_Character_From_House_Rsp
        {
            Result = 0,
            HouseInfo = ToProtoHouse(ctx.State, req.HouseId),
            HouseSysInfo = ToProtoSys(ctx.State)
        };
    }

    public SC_Claim_Dispatch_Reward_Rsp ClaimDispatchReward(GameplayContext ctx, CS_Claim_Dispatch_Reward_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        info.DispatchTime = NowUnix();
        return new SC_Claim_Dispatch_Reward_Rsp
        {
            Result = 0,
            HouseInfo = ToProtoHouse(ctx.State, req.HouseId),
            HouseSysInfo = ToProtoSys(ctx.State)
        };
    }

    public SC_Batch_Dispatch_Character_Rsp BatchDispatch(GameplayContext ctx, CS_Batch_Dispatch_Character_Req req)
    {
        var now = NowUnix();
        var rsp = new SC_Batch_Dispatch_Character_Rsp { Result = 0 };
        foreach (var item in req.DispatchList)
        {
            var info = EnsureHouse(ctx.State, item.HouseId);
            info.DispatchedChars = item.CharUid.Distinct().ToList();
            info.DispatchTime = now;
            rsp.DispatchResultList.Add(new BatchDispatchResultItem { HouseId = item.HouseId, Result = 0 });
            rsp.HouseInfoList.Add(ToProtoHouse(ctx.State, item.HouseId));
        }
        rsp.HouseSysInfo = ToProtoSys(ctx.State);
        return rsp;
    }

    public SC_Batch_Claim_Dispatch_Reward_Rsp BatchClaimDispatchReward(GameplayContext ctx)
    {
        var now = NowUnix();
        var rsp = new SC_Batch_Claim_Dispatch_Reward_Rsp { Result = 0 };
        foreach (var info in ctx.State.Houses.Values.Where(static h => h.DispatchedChars.Count > 0))
        {
            info.DispatchTime = now;
            rsp.ClaimResultList.Add(new BatchClaimDispatchRewardItem { HouseId = info.HouseId, Result = 0 });
            rsp.HouseInfoList.Add(ToProtoHouse(ctx.State, info.HouseId));
        }
        rsp.HouseSysInfo = ToProtoSys(ctx.State);
        return rsp;
    }

    public SC_Claim_House_Target_Group_Reward_Rsp ClaimTargetGroupReward(GameplayContext ctx)
    {
        var group = Math.Max(1u, ctx.State.HouseSys.CurTargetGroup);
        ctx.State.ClaimedHouseTargetGroups.Add(group);
        ctx.State.HouseSys.CurTargetGroup = group + 1;
        return new SC_Claim_House_Target_Group_Reward_Rsp { Result = 0, GroupId = group };
    }

    public SC_Upgrade_House_Sys_Rsp UpgradeHouseSys(GameplayContext ctx)
    {
        ctx.State.HouseSys.Level = Math.Max(1u, ctx.State.HouseSys.Level) + 1;
        return new SC_Upgrade_House_Sys_Rsp { Result = 0, HouseSysInfo = ToProtoSys(ctx.State) };
    }

    private HouseShopInfo BuildHouseShop(GameplayState state)
    {
        var shop = new HouseShopInfo
        {
            MemberShip = new HouseShopMemberShip { Level = Math.Max(1u, state.HouseSys.Level), Exp = 0, RefreshCost = 1000 }
        };
        if (_tables.TryGet("P_HouseShopGoodsTable", out _))
        {
            foreach (var row in _tables.Rows<P_HouseShopGoodsTable>().OrderBy(static r => r.ID).Take(12))
            {
                shop.GoodsList.Add(new HouseShopGoodsInfo
                {
                    ItemId = row.ItemId,
                    Price = row.Price,
                    ItemCount = row.ItemCount,
                    IsBought = state.HouseShopBought.GetValueOrDefault(row.ItemId) > 0
                });
            }
        }
        return shop;
    }

    public SC_House_Shop_Info_Rsp GetHouseShopInfo(GameplayContext ctx) =>
        new() { Result = 0, HouseShopInfo = BuildHouseShop(ctx.State) };

    public SC_Refresh_House_Shop_Goods_Rsp RefreshHouseShop(GameplayContext ctx)
    {
        ctx.State.HouseShopBought.Clear();
        return new SC_Refresh_House_Shop_Goods_Rsp { Result = 0, HouseShopInfo = BuildHouseShop(ctx.State) };
    }

    public SC_Buy_House_Shop_Goods_Rsp BuyHouseShopGoods(GameplayContext ctx, CS_Buy_House_Shop_Goods_Req req)
    {
        if (_tables.TryGet("P_HouseShopGoodsTable", out _))
        {
            var row = _tables.Rows<P_HouseShopGoodsTable>().FirstOrDefault(r => r.ItemId == req.ItemId);
            if (row != null)
            {
                if (row.Price > 0 && ctx.Count(DefaultGoldItemId) >= row.Price)
                    ctx.Change(DefaultGoldItemId, -(long)row.Price, (int)EnmItemReason.EnmItemChangeShopBuy);
                _drops.GrantItem(ctx, row.ItemId, Math.Max(1u, row.ItemCount), EnmItemReason.EnmItemChangeShopBuy);
                ctx.State.HouseShopBought[req.ItemId] = ctx.State.HouseShopBought.GetValueOrDefault(req.ItemId) + 1;
                ctx.State.TotalShopBuyCount++;
            }
        }
        return new SC_Buy_House_Shop_Goods_Rsp { Result = 0, HouseShopInfo = BuildHouseShop(ctx.State) };
    }

    public SC_Station_Interior_Resident_Rsp StationInteriorResident(GameplayContext ctx, CS_Station_Interior_Resident_Req req)
    {
        var info = EnsureHouse(ctx.State, req.HouseId);
        info.InteriorResidents = req.CharUid.Distinct().ToList();
        return new SC_Station_Interior_Resident_Rsp
        {
            Result = 0,
            InteriorInfo = new HouseInteriorResidentInfo
            {
                HouseId = req.HouseId,
                ResidentCharUid = { info.InteriorResidents },
                HousekeeperCharUid = req.HousekeeperCharUid
            }
        };
    }

    public SC_House_Interior_Char_Interact_Rsp InteriorCharInteract(GameplayContext ctx, CS_House_Interior_Char_Interact_Req req) =>
        new() { Result = 0 };

    public SC_House_Interior_Data_Rsp GetInteriorData(GameplayContext ctx, CS_House_Interior_Data_Req req)
    {
        var data = new InteriorFurnitureData();
        if (ctx.State.FurniturePlacements.TryGetValue(req.HouseId, out var placements))
        {
            foreach (var p in placements)
                data.Placements.Add(new FurniturePlacementInfo { PositionId = p.SlotId, FurnitureId = p.ItemId });
        }
        foreach (var (fid, cnt) in ctx.State.FurnitureInventory.OrderBy(static x => x.Key))
            data.Inventory.Add(new FurnitureInventoryInfo { FurnitureId = fid, Count = cnt });
        return new SC_House_Interior_Data_Rsp { Result = 0, HouseId = req.HouseId, Furniture = data };
    }

    public SC_Claim_Intel_Income_Rsp ClaimIntelIncome(GameplayContext ctx)
    {
        uint total = 0;
        var rsp = new SC_Claim_Intel_Income_Rsp { Result = 0 };
        foreach (var info in ctx.State.Houses.Values)
        {
            if (info.IntelPendingIncome == 0) continue;
            total += info.IntelPendingIncome;
            rsp.Details.Add(new IntelBuildingIncome { HouseId = info.HouseId, Income = info.IntelPendingIncome });
            info.IntelPendingIncome = 0;
        }
        if (total > 0)
        {
            ctx.State.TotalIntelCoinEarned += total;
            _drops.GrantItem(ctx, 21100008u, total, EnmItemReason.EnmItemChangeHouseIncome);
        }
        ctx.State.HouseIncomeClaimCount++;
        rsp.TotalIncome = total;
        return rsp;
    }

    public SC_Furniture_Save_House_Placement_Rsp SaveFurniturePlacement(
        GameplayContext ctx, CS_Furniture_Save_House_Placement_Req req)
    {
        var hid = (uint)req.HouseId;
        var list = new List<SavedFurniturePlacement>(req.Placements.Count);
        foreach (var p in req.Placements)
            list.Add(new SavedFurniturePlacement { SlotId = p.PositionId, ItemId = p.FurnitureId });
        ctx.State.FurniturePlacements[hid] = list;
        return new SC_Furniture_Save_House_Placement_Rsp { Result = 0 };
    }

    public SC_Furniture_Get_Inventory_Rsp GetFurnitureInventory(GameplayContext ctx)
    {
        var rsp = new SC_Furniture_Get_Inventory_Rsp { Result = 0 };
        foreach (var (fid, cnt) in ctx.State.FurnitureInventory.OrderBy(static x => x.Key))
            rsp.Inventory.Add(new FurnitureInventoryInfo { FurnitureId = fid, Count = cnt });
        return rsp;
    }

    public SC_House_Interior_Task_Info_Rsp GetInteriorTaskInfo(GameplayContext ctx)
    {
        var rsp = new SC_House_Interior_Task_Info_Rsp { Result = 0 };
        if (_tables.TryGet("P_HouseInteriorTaskTable", out _))
        {
            foreach (var row in _tables.Rows<P_HouseInteriorTaskTable>().OrderBy(static r => r.ID))
            {
                var args = row.Args.Select(static a => a.ToStringUtf8()).ToArray();
                var (prog, sat) = _evaluator.Evaluate(ctx.State, _regions, row.SubType, args, row.NeedCount);
                var claimed = ctx.State.ClaimedHouseInteriorTasks.Contains(row.ID);
                rsp.TaskList.Add(new CommonTaskData
                {
                    TaskId = row.ID,
                    Progress = (uint)Math.Min(claimed ? Math.Max(prog, row.NeedCount) : prog, uint.MaxValue),
                    IsFinished = claimed || sat,
                    HasClaimed = claimed
                });
            }
        }
        if (_tables.TryGet("P_HouseInteriorChapterTable", out _))
        {
            foreach (var ch in _tables.Rows<P_HouseInteriorChapterTable>().OrderBy(static r => r.ChapterID))
            {
                var claimed = ctx.State.ClaimedHouseInteriorChapters.Contains(ch.ChapterID);
                var count = (uint)ctx.State.ClaimedHouseInteriorTasks.Count;
                rsp.ChapterList.Add(new CommonTaskData
                {
                    TaskId = ch.ChapterID,
                    Progress = claimed ? Math.Max(count, ch.FinishTaskCount) : count,
                    IsFinished = claimed || count >= ch.FinishTaskCount,
                    HasClaimed = claimed
                });
            }
        }
        return rsp;
    }

    public SC_House_Interior_Task_Claim_Rsp ClaimInteriorTask(GameplayContext ctx, CS_House_Interior_Task_Claim_Req req)
    {
        var rsp = new SC_House_Interior_Task_Claim_Rsp { Result = 0 };
        if (_tables.TryGet<P_HouseInteriorTaskTable>(req.TaskId, out var row) &&
            ctx.State.ClaimedHouseInteriorTasks.Add(req.TaskId))
        {
            var rewards = ProgressionSystemsService.ParseItemPairs(row.RewardList);
            foreach (var (itemId, count) in rewards)
                _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeHouseIncome);
            DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeHouseIncome);
            rsp.TaskList.Add(new CommonTaskData
            {
                TaskId = req.TaskId,
                Progress = (uint)Math.Min(row.NeedCount, uint.MaxValue),
                IsFinished = true,
                HasClaimed = true
            });
        }
        return rsp;
    }

    public SC_House_Interior_Chapter_Claim_Rsp ClaimInteriorChapter(GameplayContext ctx, CS_House_Interior_Chapter_Claim_Req req)
    {
        if (_tables.TryGet("P_HouseInteriorChapterTable", out _))
        {
            var ch = _tables.Rows<P_HouseInteriorChapterTable>().FirstOrDefault(r => r.ChapterID == req.ChapterId);
            if (ch != null && ctx.State.ClaimedHouseInteriorChapters.Add(req.ChapterId))
            {
                var rewards = ProgressionSystemsService.ParseItemPairs(ch.RewardList);
                foreach (var (itemId, count) in rewards)
                    _drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeHouseIncome);
                DropService.PushAwardShow(ctx, rewards, EnmItemReason.EnmItemChangeHouseIncome);
            }
        }
        return new SC_House_Interior_Chapter_Claim_Rsp
        {
            Result = 0,
            ChapterData = new CommonTaskData { TaskId = req.ChapterId, IsFinished = true, HasClaimed = true }
        };
    }

    public SC_House_Butler_Info_Rsp GetButlerInfo(GameplayContext ctx, CS_House_Butler_Info_Req req)
    {
        var rsp = new SC_House_Butler_Info_Rsp { Result = 0, HouseId = req.HouseId };
        if (_tables.TryGet("P_HouseInteriorButlerSkillTable", out _))
        {
            foreach (var grp in _tables.Rows<P_HouseInteriorButlerSkillTable>().GroupBy(static r => r.SkillGroup).OrderBy(static g => g.Key))
            {
                var lv = ctx.State.ButlerSkills.GetValueOrDefault(grp.Key, grp.Any(static r => r.DefaultUnlock) ? 1u : 0u);
                rsp.SkillList.Add(new ButlerSkillData
                {
                    SkillGroup = grp.Key,
                    Level = lv,
                    LevelCap = grp.Max(static r => r.SkillLevel)
                });
            }
        }
        return rsp;
    }

    public SC_House_Butler_Upgrade_Skill_Rsp UpgradeButlerSkill(GameplayContext ctx, CS_House_Butler_Upgrade_Skill_Req req)
    {
        var next = ctx.State.ButlerSkills.GetValueOrDefault(req.SkillGroup) + 1;
        ctx.State.ButlerSkills[req.SkillGroup] = next;
        return new SC_House_Butler_Upgrade_Skill_Rsp
        {
            Result = 0,
            SkillList = { new ButlerSkillData { SkillGroup = req.SkillGroup, Level = next } }
        };
    }

    public SC_House_Butler_Claim_Periodic_Rsp ClaimButlerPeriodic(GameplayContext ctx, CS_House_Butler_Claim_Periodic_Req req) =>
        new()
        {
            Result = 0,
            HouseId = req.HouseId,
            Claimed = new ButlerPendingInfo { SkillGroup = req.SkillGroup }
        };

    public SC_House_Butler_Claim_All_Periodic_Rsp ClaimAllButlerPeriodic(GameplayContext ctx, CS_House_Butler_Claim_All_Periodic_Req req) =>
        new() { Result = 0, HouseId = req.HouseId };
}
