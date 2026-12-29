using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using static Pb.Network.EnmItemReason;
using static Pb.Network.EnmTextCode;

namespace SilverPalace.Game.Motives;

public sealed partial class MotiveService
{
    private uint Currency(string name) => _tables.Get<P_MoneyTable>(_config[name], "MoneyType").ItemID;

    private OwnedMotive[] Materials(GameplayContext ctx, OwnedMotive target, IReadOnlyList<ulong> ids)
    {
        if (ids.Count > _config["CostCountMax"]) throw new RuleViolation(EnmTextParamNotValid);
        if (ids.Contains(target.Uid)) throw new RuleViolation(EnmTextMotiveLevelupUseSelf);
        if (ids.Distinct().Count() != ids.Count) throw new RuleViolation(EnmTextMotiveRepeat);
        var list = ids.Select(id => Get(ctx, id)).ToArray();
        foreach (var item in list)
        {
            if (item.Locked) throw new RuleViolation(EnmTextMotiveLocked);
            if (Wearer(ctx, item.Uid) != null) throw new RuleViolation(EnmTextMotiveEquiped);
            if (_tables.Get<P_MotiveTable>(item.MotiveId).MotiveType == 2)
                throw new RuleViolation(EnmTextMotiveSouvenirCannotCost);
        }
        return list;
    }

    private static void Consume(GameplayContext ctx, OwnedMotive[] materials, EnmItemReason reason)
    {
        if (materials.Length == 0) return;
        var removed = new SC_Motive_Remove_Ntf { Reason = reason };
        foreach (var material in materials)
        {
            ctx.State.Motives.Owned.Remove(material.Uid);
            removed.MotiveUniqIds.Add(material.Uid);
        }
        ctx.Notify(EClientServerCmds.ScMotiveRemoveNtf, removed);
    }

    public SC_Motive_LevelUp LevelUp(GameplayContext ctx, CS_Motive_LevelUp request)
    {
        var target = Get(ctx, request.MotiveUniqId);
        var config = _tables.Get<P_MotiveTable>(target.MotiveId);
        if (!_caps.TryGetValue(target.BreakLevel, out var cap)) throw new RuleViolation(EnmTextMotiveConfInvalid);
        if (target.Level >= cap)
            throw new RuleViolation(_caps.GetValueOrDefault(target.BreakLevel + 1) > cap
                ? EnmTextMotiveNeedBreak : EnmTextMotiveLevelReachedMax);
        var materials = Materials(ctx, target, request.MotiveUniqIds);
        long exp = target.Exp;
        long count = materials.Length;
        var items = new Dictionary<uint, long>();
        foreach (var item in request.Items)
        {
            if (item.Count == 0 || !_experience.TryGetValue(item.ItemId, out var value))
                throw new RuleViolation(EnmTextMotiveLevelupItemInvalid);
            count += item.Count;
            if (count > _config["CostCountMax"]) throw new RuleViolation(EnmTextParamNotValid);
            items[item.ItemId] = items.GetValueOrDefault(item.ItemId) + item.Count;
            if (items[item.ItemId] > ctx.Count(item.ItemId)) throw new RuleViolation(EnmTextMotiveLevelupCostItemFailed);
            exp += (long)value * item.Count;
        }
        if (count == 0) throw new RuleViolation(EnmTextMotiveLevelupItemInvalid);
        foreach (var source in materials)
        {
            var rare = _tables.Get<P_MotiveTable>(source.MotiveId).Rare;
            var baseExp = rare switch
            {
                3 => _config["RExp"], 4 => _config["SRExp"], 5 => _config["SSRExp"],
                _ => throw new RuleViolation(EnmTextMotiveConfInvalid)
            };
            long invested = source.Exp;
            for (uint i = 1; i < source.Level; i++)
            {
                if (!_costs.TryGetValue((rare, i), out var prior) || prior.MaxExp == 0)
                    throw new RuleViolation(EnmTextMotiveConfInvalid);
                invested += prior.MaxExp;
            }
            exp += baseExp * (long)source.Refine + invested * _config["ExpRecycleRate"] / 10000;
        }
        long money = 0;
        var level = target.Level;
        while (level < cap)
        {
            if (!_costs.TryGetValue((config.Rare, level), out var cost) || cost.MaxExp == 0)
                throw new RuleViolation(EnmTextMotiveConfInvalid);
            if (exp < cost.MaxExp) break;
            exp -= cost.MaxExp;
            money += cost.Money;
            level++;
        }
        var currency = Currency("LevelUpCurrencyID");
        if (ctx.Count(currency) < money) throw new RuleViolation(EnmTextMotiveLevelupMoneyNotEnough);
        foreach (var (id, amount) in items) ctx.Change(id, -amount, (int)EnmItemChangeMotiveLevelUp);
        if (money > 0) ctx.Change(currency, -money, (int)EnmItemChangeMotiveLevelUp);
        Consume(ctx, materials, EnmItemChangeMotiveLevelUp);
        var response = new SC_Motive_LevelUp { MotiveUniqId = target.Uid, OldLevel = target.Level, NewLevel = level };
        if (level == cap)
        {
            foreach (var (id, unit) in _experience.OrderByDescending(x => x.Value))
            {
                var refund = exp / unit;
                if (refund == 0) continue;
                ctx.Change(id, refund, (int)EnmItemChangeMotiveLevelUpRecycle);
                response.RecycleItems.Add(new ItemIdCount { ItemId = id, Count = checked((uint)refund) });
                exp %= unit;
            }
            exp = 0;
        }
        target.Level = level;
        response.Exp = target.Exp = checked((uint)exp);
        Changed(ctx, target, EnmItemChangeMotiveLevelUp, response.OldLevel != level);
        return response;
    }

    public SC_Motive_Break Break(GameplayContext ctx, CS_Motive_Break request)
    {
        var target = Get(ctx, request.MotiveUniqId);
        var rank = target.BreakLevel;
        var template = _tables.Get<P_MotiveTable>(target.MotiveId).BreakTemplateID;
        if (!_caps.TryGetValue(rank, out var cap)) throw new RuleViolation(EnmTextMotiveConfInvalid);
        if (!_caps.ContainsKey(rank + 1)) throw new RuleViolation(EnmTextMotiveBreakReachedMax);
        if (target.Level != cap) throw new RuleViolation(EnmTextMotiveNeedLevelUp);
        if (!_breaks.TryGetValue((template, rank), out var cost) ||
            !_tables.TryGet<P_MotiveBreakLimitTable>(rank, out var limit, "BreakLevel") ||
            cost.CostItemID.Count != cost.CostItemCount.Count || cost.CostItemCount.Contains(0) ||
            (cost.CostItemID.Count == 0 && cost.CostCurrency == 0))
            throw new RuleViolation(EnmTextMotiveConfInvalid);
        if (ctx.State.WorldLevel < limit.NeedWorldLevel) throw new RuleViolation(EnmTextMotiveBreakNeedWorldLevel);
        var currency = Currency("BreakUpCurrencyID");
        if (ctx.Count(currency) < cost.CostCurrency) throw new RuleViolation(EnmTextMotiveBreakMoneyNotEnough);
        for (var i = 0; i < cost.CostItemID.Count; ++i)
        {
            if (ctx.Count(cost.CostItemID[i]) < cost.CostItemCount[i])
                throw new RuleViolation(EnmTextMotiveBreakItemNotEnough);
            ctx.Change(cost.CostItemID[i], -(long)cost.CostItemCount[i], (int)EnmItemChangeMotiveBreak);
        }
        if (cost.CostCurrency != 0) ctx.Change(currency, -(long)cost.CostCurrency, (int)EnmItemChangeMotiveBreak);
        target.BreakLevel++;
        Changed(ctx, target, EnmItemChangeMotiveBreak);
        return new() { MotiveUniqId = target.Uid, OldBreakLevel = rank, NewBreakLevel = target.BreakLevel };
    }

    public SC_Motive_RefineUp Refine(GameplayContext ctx, CS_Motive_RefineUp request)
    {
        var target = Get(ctx, request.MotiveUniqId);
        var config = _tables.Get<P_MotiveTable>(target.MotiveId);
        var materials = Materials(ctx, target, request.RefineMotiveUniqIds);
        if (materials.Length == 0 || materials.Any(m => m.MotiveId != target.MotiveId))
            throw new RuleViolation(EnmTextMotiveLevelupItemInvalid);
        var rank = checked((uint)(target.Refine + materials.Sum(m => (long)m.Refine)));
        if (!_tables.Rows<P_MotiveRefineTemplateTable>().Any(row =>
            row.TemplateID == config.RefineTemplateID && row.RefineLevel == rank))
            throw new RuleViolation(EnmTextMotiveRefineMax);
        Consume(ctx, materials, EnmItemChangeMotiveRefineUp);
        var old = target.Refine;
        target.Refine = rank;
        Changed(ctx, target, EnmItemChangeMotiveRefineUp);
        return new() { MotiveUniqId = target.Uid, OldRefine = old, CurrentRefine = rank };
    }

    public ItemIdCount[] Decompose(GameplayContext ctx, IReadOnlyList<ulong> ids)
    {
        if (ids.Count == 0) throw new RuleViolation(EnmTextParamNotValid);
        if (ids.Count > _decomposeLimit) throw new RuleViolation(EnmTextDecomposeCountExceed);
        if (ids.Distinct().Count() != ids.Count) throw new RuleViolation(EnmTextMotiveRepeat);
        var materials = ids.Select(id => Get(ctx, id)).ToArray();
        var rewards = new Dictionary<uint, uint>();
        foreach (var item in materials)
        {
            if (!_tables.TryGet<P_MotiveTable>(item.MotiveId, out var template))
                throw new RuleViolation(EnmTextMotiveConfInvalid);
            if (template.MotiveType == 2) throw new RuleViolation(EnmTextMotiveDecomposeSouvenir);
            if (template.Rare == 5) throw new RuleViolation(EnmTextMotiveDecomposeSsr);
            if (item.Locked) throw new RuleViolation(EnmTextMotiveLocked);
            if (Wearer(ctx, item.Uid) != null) throw new RuleViolation(EnmTextMotiveEquiped);
            if (item.Level != _config["LevelMin"] || item.Exp != 0 ||
                item.BreakLevel != _config["BreakLevelMin"] || item.Refine != _config["RefineMin"])
                throw new RuleViolation(EnmTextMotiveDecomposeDeveloped);
            if (!_decomposeRewards.TryGetValue(template.Rare, out var drops) || drops.Length == 0)
                throw new RuleViolation(EnmTextMotiveConfInvalid);
            foreach (var (id, count) in drops)
                rewards[id] = checked(rewards.GetValueOrDefault(id) + count);
        }
        foreach (var (id, count) in rewards) ctx.Change(id, count, (int)EnmItemChangeDecomposeMotives);
        Consume(ctx, materials, EnmItemChangeDecomposeMotives);
        return rewards.Select(pair => new ItemIdCount { ItemId = pair.Key, Count = pair.Value }).ToArray();
    }
}
