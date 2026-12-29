using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using static Pb.Network.EnmItemReason;
using static Pb.Network.EnmTextCode;

namespace SilverPalace.Game.Characters;

public sealed partial class CharacterService
{
    private readonly ITableManager _tables;
    private readonly uint _coins;
    private readonly uint _femaleMainCharacterId;
    private readonly uint _maleMainCharacterId;
    private readonly Dictionary<uint, uint> _experience;
    private readonly Dictionary<(int Rare, uint Level), P_LevelUpCostTable> _costs;
    private readonly Dictionary<(uint Break, uint Level), P_LevelUpTemplateTable> _growth;
    private readonly Dictionary<uint, uint> _caps;
    private readonly Dictionary<(uint Template, uint Break), P_BreakTemplateTable> _breaks;
    private readonly Dictionary<(uint RefineId, uint Level), uint> _mainEquipRefine;
    private readonly Dictionary<(uint UpgradeId, uint Level), uint> _enchantFactors;
    private readonly Dictionary<(uint ScaleId, int Rare, uint Level), uint> _subEquipScales;
    private readonly Dictionary<uint, int> _equipRare;
    private readonly Dictionary<uint, int> _fixedMaxLiquid;

    public CharacterService(ITableManager tables)
    {
        _tables = tables;
        var config = tables.Rows<P_CharacterConstConfig>().ToDictionary(x => x.Key.ToStringUtf8(), x => x.Value);
        _coins = tables.Get<P_MoneyTable>(config["CurrencyID"], "MoneyType").ItemID;
        _femaleMainCharacterId = config["FemaleMainCharacterID"];
        _maleMainCharacterId = config["MaleMainCharacterID"];
        _experience = config.Where(x => x.Key.StartsWith("LevelUpItemID", StringComparison.Ordinal))
            .ToDictionary(x => x.Value, x => tables.Get<P_ItemTable>(x.Value).Param.Single());
        if (_experience.Count == 0 || _experience.ContainsValue(0))
            throw new InvalidDataException("Invalid character experience item configuration.");
        _costs = tables.Rows<P_LevelUpCostTable>().ToDictionary(x => (x.Rare, x.Level));
        _growth = tables.Rows<P_LevelUpTemplateTable>().ToDictionary(x => (x.BreakLevel, x.Level));
        _caps = _growth.Keys.GroupBy(x => x.Break).ToDictionary(g => g.Key, g => g.Max(x => x.Level));
        _breaks = tables.Rows<P_BreakTemplateTable>().ToDictionary(x => (x.TemplateId, x.BreakLevel));
        _nodes = tables.Rows<P_TalentNodeTable>().ToDictionary(x => (x.TemplateID, x.NodeID));
        _skills = tables.Rows<P_TalentSkillContentTable>().ToDictionary(x => (x.CharacterID, x.NodeID, x.Level));
        _talentStats = tables.Rows<P_TalentAttributeContentTable>().ToDictionary(x => (x.CharacterID, x.NodeID));
        _points = tables.Rows<P_ConstellationTable>().ToDictionary(x => (x.CharacterID, x.Point));
        _permyriad = tables.Rows<S_BattleAttributeTable>()
            .ToDictionary(x => checked((int)x.ID), x => x.AllowPermyriad);
        _mainEquipRefine = tables.Rows<P_MainEquipmentRefineTable>()
            .ToDictionary(x => (x.RefineID, x.SubAttributeLevel), x => x.SubAttributeScale);
        _enchantFactors = tables.Rows<P_MainEquipmentEnchantLvTable>()
            .ToDictionary(x => (x.UpgradeID, x.Level), x => x.Factor == 0 ? 10000u : x.Factor);
        _subEquipScales = tables.Rows<P_SubEquipmentAttrScaleTable>()
            .ToDictionary(x => (x.ScaleID, x.Rare, x.EquipmentLevel), x => x.AttributeScale);
        _equipRare = new Dictionary<uint, int>();
        foreach (var item in tables.Rows<P_ItemTable>())
        {
            if (item.UseType != AddEquipment || item.Param.Count == 0) continue;
            var equipId = item.Param[0];
            if (tables.TryGet<P_SubEquipmentTable>(equipId, out _) ||
                tables.TryGet<P_MainEquipmentTable>(equipId, out _))
                _equipRare.TryAdd(equipId, item.Rare);
        }
        foreach (var item in tables.Rows<P_ItemTable>())
        {
            if (item.UseType == AddEquipment || item.Param.Count == 0) continue;
            var equipId = item.Param[0];
            if (tables.TryGet<P_SubEquipmentTable>(equipId, out _) ||
                tables.TryGet<P_MainEquipmentTable>(equipId, out _))
                _equipRare.TryAdd(equipId, item.Rare);
        }
        _fixedMaxLiquid = new Dictionary<uint, int>();
        if (tables.TryGet("C_FixedAttributeTable", out var fixedTable))
        {
            foreach (var row in fixedTable.Rows)
            {
                if (!row.TryGet<uint>("ID", out var id)) continue;
                if (row.TryGet<int>("PERMANENT_LIQUID_MAX", out var intMax))
                    _fixedMaxLiquid[id] = checked(intMax * 10000);
                else if (row.TryGet<uint>("PERMANENT_LIQUID_MAX", out var uintMax))
                    _fixedMaxLiquid[id] = checked((int)uintMax * 10000);
            }
        }
        else
        {
            foreach (var row in tables.Rows<S_FixedAttributeTable>())
                _fixedMaxLiquid[row.ID] = checked(row.PERMANENTLIQUIDMAX * 10000);
        }
    }

    public int DefaultTrialPermanentLiquid(uint characterId) =>
        _tables.TryGet<P_CharacterTable>(characterId, out var row)
            ? _fixedMaxLiquid.GetValueOrDefault(row.FixedAttributeId, 0)
            : 0;

    public uint ProtagonistCharacterId(int gender) =>
        gender == (int)EnmGender.Male ? _maleMainCharacterId : _femaleMainCharacterId;

    public uint SiblingCharacterId(int gender) =>
        gender == (int)EnmGender.Male ? _femaleMainCharacterId : _maleMainCharacterId;

    public int DefaultHeadIconForGender(int gender)
    {
        var charId = ProtagonistCharacterId(gender);
        if (_tables.TryGet<P_CharacterTable>(charId, out var row))
        {
            foreach (var itemId in row.UnlockGainItems)
            {
                if (_tables.TryGet<P_ItemTable>(itemId, out var item) && item.UseType == AddHeadIcon &&
                    item.Param.Count == 1 && _tables.TryGet<P_HeadIconTable>(item.Param[0], out _))
                    return checked((int)item.Param[0]);
            }
        }
        return gender == (int)EnmGender.Male ? 22210012 : 22210011;
    }

    public void Initialize(GameplayState state, int gender = 0)
    {
        var roster = state.Characters;
        if (roster.Owned.Count > 0) return;
        roster.AttributeScale = 10000;
        var hasGender = gender is (int)EnmGender.Male or (int)EnmGender.Female;
        foreach (var rawId in _tables.Get<S_PlayerIniTable>(1).CharacterId)
        {
            var id = hasGender && (rawId == _femaleMainCharacterId || rawId == _maleMainCharacterId)
                ? ProtagonistCharacterId(gender)
                : rawId;
            Add(roster, id);
            foreach (var item in _tables.Get<P_CharacterTable>(id).UnlockGainItems)
                roster.UnlockedHeadIcons.Add(HeadIcon(item));
        }
    }

    public bool SyncProtagonistGender(GameplayState state, int gender)
    {
        var migrated = false;
        if (state.Characters.Owned.Count > 0 && state.Characters.AttributeScale != 10000)
        {
            foreach (var owned in state.Characters.Owned.Values)
            {
                owned.CurrentHp = null;
                if (owned.PermanentLiquid is > 0 and < 10000)
                    owned.PermanentLiquid = checked(owned.PermanentLiquid * 10000);
            }
            state.Characters.AttributeScale = 10000;
            migrated = true;
        }
        if (gender is not ((int)EnmGender.Male or (int)EnmGender.Female)) return migrated;
        var roster = state.Characters;
        if (roster.Owned.Count == 0)
        {
            Initialize(state, gender);
            return true;
        }
        var main = roster.Owned.GetValueOrDefault(roster.MainInstanceId)
            ?? roster.Owned.Values.FirstOrDefault(c =>
                c.CharacterId == _femaleMainCharacterId || c.CharacterId == _maleMainCharacterId);
        if (main == null) return migrated;

        var changed = false;
        if (roster.MainInstanceId != main.InstId)
        {
            roster.MainInstanceId = main.InstId;
            changed = true;
        }

        var targetId = ProtagonistCharacterId(gender);
        if (main.CharacterId != targetId)
        {
            var previousId = main.CharacterId;
            main.CharacterId = targetId;
            if (main.SkinId != 0 &&
                (!_tables.TryGet<P_CharacterSkinTable>(main.SkinId, out var skin) || skin.CharacterID != targetId))
                main.SkinId = 0;

            foreach (var node in main.Talents.Keys.ToArray())
            {
                if (!_talentStats.ContainsKey((targetId, node)) &&
                    !_skills.Keys.Any(k => k.Character == targetId && k.Node == node))
                    main.Talents.Remove(node);
            }
            main.Points.RemoveAll(point => !_points.ContainsKey((targetId, point)));

            if (!roster.Owned.Values.Any(c => c.InstId != main.InstId && c.CharacterId == previousId) &&
                _tables.TryGet<P_CharacterTable>(previousId, out var prevRow))
            {
                foreach (var item in prevRow.UnlockGainItems)
                    roster.UnlockedHeadIcons.Remove(HeadIcon(item));
            }
            changed = true;
        }

        if (_tables.TryGet<P_CharacterTable>(targetId, out var targetRow))
        {
            foreach (var item in targetRow.UnlockGainItems)
                if (roster.UnlockedHeadIcons.Add(HeadIcon(item)))
                    changed = true;
        }
        return changed || migrated;
    }

    private OwnedCharacter Add(CharacterState roster, uint id)
    {
        if (!_tables.TryGet<P_CharacterTable>(id, out _)) throw new RuleViolation(EnmTextCharacterNotExist);
        var inst = Diagnostics.Replay.ReplayRngContext.Current?.TryTakeCharacterInstId(id, out var syncedInst) == true &&
                   syncedInst != 0 && !roster.Owned.ContainsKey(syncedInst)
            ? syncedInst
            : checked(roster.Owned.Keys.DefaultIfEmpty().Max() + 1);
        var character = new OwnedCharacter { InstId = inst, CharacterId = id };
        roster.Owned.Add(inst, character);
        if (roster.MainInstanceId == 0) roster.MainInstanceId = inst;
        return character;
    }

    private static OwnedCharacter Require(GameplayContext context, ulong id) =>
        context.State.Characters.Owned.GetValueOrDefault(id) ?? throw new RuleViolation(EnmTextCharacterNotExist);

    public SC_Character_List_Rsp List(GameplayContext context, CS_Character_List_Req request) => new()
    {
        List = { context.State.Characters.Owned.Values.OrderBy(x => x.InstId).Select(x => x.Snapshot()) },
        UnlockedSkinIds = { context.State.Characters.UnlockedSkins.Order() }
    };

    public SC_Character_Level_Up LevelUp(GameplayContext context, CS_Character_Level_Up request)
    {
        var character = Require(context, request.InstId);
        if (request.Items.Count == 0) throw new RuleViolation(EnmTextCharacterLevelUpItemsEmpty);
        if (!_caps.TryGetValue(character.BreakLevel, out var cap))
            throw new RuleViolation(EnmTextCharacterLevelUpConfInvalid);
        if (character.Level >= cap)
            throw new RuleViolation(_caps.ContainsKey(character.BreakLevel + 1)
                ? EnmTextCharacterLevelUpNeedBreak : EnmTextCharacterLevelUpMaxLimit);

        var costs = new Dictionary<uint, long>();
        long exp = character.Exp;
        foreach (var item in request.Items)
        {
            if (item.Count == 0 || !_experience.TryGetValue(item.ItemId, out var value))
                throw new RuleViolation(EnmTextCharacterLevelUpItemInvalid);
            var count = costs.GetValueOrDefault(item.ItemId) + item.Count;
            if (count > context.Count(item.ItemId)) throw new RuleViolation(EnmTextCharacterLevelUpCostItemFailed);
            costs[item.ItemId] = count;
            exp = checked(exp + (long)value * item.Count);
        }

        var rare = _tables.Get<P_CharacterTable>(character.CharacterId).RareType;
        long money = 0;
        var level = character.Level;
        while (level < cap)
        {
            if (!_costs.TryGetValue((rare, level), out var cost) || cost.MaxExp == 0)
                throw new RuleViolation(EnmTextCharacterLevelUpConfInvalid);
            if (exp < cost.MaxExp) break;
            exp -= cost.MaxExp;
            money += cost.Money;
            level++;
        }
        if (context.Count(_coins) < money) throw new RuleViolation(EnmTextCharacterLevelUpCostMoneyFailed);
        foreach (var (id, count) in costs) context.Change(id, -count, (int)EnmItemChangeCharacterLevelUp);
        if (money > 0) context.Change(_coins, -money, (int)EnmItemChangeCharacterLevelUp);

        var response = new SC_Character_Level_Up();
        if (level == cap)
        {
            // Return only whole books at the break cap, using the largest denominations first.
            foreach (var (id, value) in _experience.OrderByDescending(x => x.Value))
            {
                var count = exp / value;
                if (count == 0) continue;
                context.Change(id, count, (int)EnmItemChangeCharacterLevelupRecycle);
                response.RecycleItems.Add(new ItemIdCount { ItemId = id, Count = checked((uint)count) });
                exp %= value;
            }
            exp = 0;
        }
        var changed = character.Level != level;
        character.Level = level;
        character.Exp = checked((uint)exp);
        response.CurrentData = character.Snapshot();
        if (changed) NotifyAttributes(context, character);
        return response;
    }

    public SC_Character_Level_Break Break(GameplayContext context, CS_Character_Level_Break request)
    {
        var character = Require(context, request.InstId);
        var rank = character.BreakLevel;
        if (!_caps.ContainsKey(rank + 1)) throw new RuleViolation(EnmTextCharacterLevelBreakLevelMaxLimit);
        if (character.Level < _caps[rank]) throw new RuleViolation(EnmTextCharacterLevelBreakNeedLevelUp);
        var template = _tables.Get<P_CharacterTable>(character.CharacterId).BreakUpTemplateID;
        // Costs and world gates belong to the current rank. Rewards belong to the achieved rank.
        if (!_breaks.TryGetValue((template, rank), out var cost) ||
            !_tables.TryGet<P_BreakLimitTable>(rank, out var limit, "BreakLevel"))
            throw new RuleViolation(EnmTextCharacterLevelBreakConfInvalid);
        if (context.State.WorldLevel < limit.NeedWorldLevel)
            throw new RuleViolation(EnmTextCharacterLevelBreakNeedWorldLevel);
        Pay(context, cost.CostItemID, cost.CostItemCount, cost.CostCurrency, EnmItemChangeCharacterBreak);
        character.BreakLevel++;
        NotifyAttributes(context, character);
        return new() { CurrentData = character.Snapshot() };
    }

    public SC_Character_Break_Reward_Claim Claim(GameplayContext context, CS_Character_Break_Reward_Claim request)
    {
        var character = Require(context, request.InstId);
        var template = _tables.Get<P_CharacterTable>(character.CharacterId).BreakUpTemplateID;
        if (request.BreakLv == 0 || !_breaks.TryGetValue((template, request.BreakLv), out var row))
            throw new RuleViolation(EnmTextCharacterBreakLvInvalid);
        if (request.BreakLv > character.BreakLevel) throw new RuleViolation(EnmTextCharacterBreakNotReached);
        if (character.ClaimedBreakLevels.Contains(request.BreakLv))
            throw new RuleViolation(EnmTextCharacterBreakRewardAlreadyClaimed);
        if (row.AwardItemID.Count == 0 || row.AwardItemID.Count != row.AwardItemCount.Count ||
            row.AwardItemCount.Contains(0)) throw new RuleViolation(EnmTextCharacterBreakRewardNone);
        for (var i = 0; i < row.AwardItemID.Count; i++)
            context.Change(row.AwardItemID[i], row.AwardItemCount[i], (int)EnmItemChangeCharacterBreakReward);
        character.ClaimedBreakLevels.Add(request.BreakLv);
        return new() { CurrentData = character.Snapshot() };
    }

    private void Pay(GameplayContext context, IList<uint> ids, IList<uint> counts, uint money, EnmItemReason reason)
    {
        var isBreak = reason == EnmItemChangeCharacterBreak;
        if (ids.Count != counts.Count || counts.Contains(0) || ids.Count == 0 && money == 0)
            throw new RuleViolation(isBreak ? EnmTextCharacterLevelBreakConfInvalid : EnmTextTalentContentInvalid);
        if (context.Count(_coins) < money)
            throw new RuleViolation(isBreak ? EnmTextCharacterLevelBreakMoneyNotEnough : EnmTextMoneyNotEnough);
        for (var i = 0; i < ids.Count; i++)
        {
            if (context.Count(ids[i]) < counts[i])
                throw new RuleViolation(isBreak ? EnmTextCharacterLevelBreakCostItemFailed : EnmTextItemNotEnough);
            context.Change(ids[i], -(long)counts[i], (int)reason);
        }
        if (money > 0) context.Change(_coins, -(long)money, (int)reason);
    }
}
