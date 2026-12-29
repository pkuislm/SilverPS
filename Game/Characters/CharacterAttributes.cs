using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;

namespace SilverPalace.Game.Characters;

public sealed partial class CharacterService
{
    private readonly Dictionary<int, bool> _permyriad;

    // OutsideAttributeSource in the client. Keep the breakdown and the totals on one calculation path.
    private enum Source { Init = 1, Level = 2, Motive = 3, Talent = 4, Equipment = 5, Break = 7, Constellation = 8 }

    private IEnumerable<PBAttribDetailDataElem> Contributions(OwnedCharacter character, MotiveState? motives)
    {
        var stats = new SortedDictionary<int, PBAttribDetailDataElem>();
        var config = _tables.Get<P_CharacterTable>(character.CharacterId);
        var attributes = _tables.Get<P_DevelopAttributeTable>(config.DevelopAttributeId);
        if (!_growth.TryGetValue((character.BreakLevel, character.Level), out var current))
            throw new RuleViolation(EnmTextCode.EnmTextCharacterLevelUpConfInvalid);

        void AddWire(int id, AttrModKind kind, int wireAmount, Source source)
        {
            if (wireAmount == 0) return;
            if (!stats.TryGetValue(id, out var stat))
                stats.Add(id, stat = new PBAttribDetailDataElem { AttribType = id });
            var part = stat.Sources.FirstOrDefault(x => x.AttribSource == (int)source);
            if (part == null) stat.Sources.Add(part = new PBAttribDetailSourceElem { AttribSource = (int)source });
            switch (kind)
            {
                case AttrModKind.Multi: part.TotalMulti += wireAmount; break;
                case AttrModKind.Add: part.TotalAdd += wireAmount; break;
                default: part.TotalBase += wireAmount; break;
            }
        }

        void AddScaled(string rawName, long configValue, long scalePermyriad, Source source)
        {
            if (configValue == 0) return;
            if (!AttributeCatalog.TryResolve(rawName, _permyriad, out var id, out var kind, out var isPermyriad))
                return;
            var wire = AttributeCatalog.ScaleToWire(configValue, scalePermyriad, isPermyriad);
            AddWire(id, kind, wire, source);
        }

        void Scaled(string name, int baseValue, Func<P_LevelUpTemplateTable, uint> scale)
        {
            if (!AttributeCatalog.TryResolve(name, _permyriad, out var id, out var kind, out var isPermyriad))
                return;
            int Value(P_LevelUpTemplateTable row) => AttributeCatalog.ScaleToWire(baseValue, scale(row), isPermyriad);
            var initial = Value(_growth[(0, 1)]);
            var breaks = 0;
            for (uint i = 0; i < character.BreakLevel; i++)
            {
                var level = _caps[i];
                breaks += Value(_growth[(i + 1, level)]) - Value(_growth[(i, level)]);
            }
            AddWire(id, kind, initial, Source.Init);
            AddWire(id, kind, Value(current) - initial - breaks, Source.Level);
            AddWire(id, kind, breaks, Source.Break);
        }

        Scaled("MAXHP", attributes.MAXHP, x => x.ScaleMAXHP);
        Scaled("ATK", attributes.ATK, x => x.ScaleATK);
        Scaled("DEF", attributes.DEF, x => x.ScaleDEF);
        foreach (var field in P_DevelopAttributeTable.Descriptor.Fields.InDeclarationOrder())
        {
            if (field.Name is "ID" or "MAXHP" or "ATK" or "DEF") continue;
            AddScaled(field.Name, (int)field.Accessor.GetValue(attributes), 10000, Source.Init);
        }

        void AddMotive(uint motiveId, uint breakLevel, uint level, uint refineLevel)
        {
            var weapon = _tables.Get<P_MotiveTable>(motiveId);
            var scale = _tables.Rows<P_MotiveLevelTemplateTable>().SingleOrDefault(row =>
                row.BreakLevel == breakLevel && row.Level == level);
            var refine = _tables.Rows<P_MotiveRefineTemplateTable>().SingleOrDefault(row =>
                row.TemplateID == weapon.RefineTemplateID && row.RefineLevel == refineLevel);
            if (scale == null || refine == null || weapon.SubAttributeType.Count != weapon.SubAttributeValue.Count)
                throw new RuleViolation(EnmTextCode.EnmTextMotiveConfInvalid);
            AddScaled("MAXHP", weapon.MAXHP, scale.ScaleMAXHP, Source.Motive);
            AddScaled("ATK", weapon.ATK, scale.ScaleATK, Source.Motive);
            for (var i = 0; i < weapon.SubAttributeType.Count; ++i)
                AddScaled(weapon.SubAttributeType[i].ToStringUtf8(), weapon.SubAttributeValue[i],
                    refine.SubAttributeScale, Source.Motive);
        }

        void AddTrialEquipment(TrialLoadout trial)
        {
            if (trial.MainEquipmentDataId != 0 &&
                _tables.TryGet<P_TmpMainEquipmentTable>(trial.MainEquipmentDataId, out var tmpMain) &&
                _tables.TryGet<P_MainEquipmentTable>(tmpMain.EquipmentID, out var mainEquip))
            {
                if (!mainEquip.MainAttributeType1.IsEmpty && mainEquip.MainAttributeValue1 != 0)
                    AddScaled(mainEquip.MainAttributeType1.ToStringUtf8(), mainEquip.MainAttributeValue1, 10000, Source.Equipment);
                if (!mainEquip.MainAttributeType2.IsEmpty && mainEquip.MainAttributeValue2 != 0)
                    AddScaled(mainEquip.MainAttributeType2.ToStringUtf8(), mainEquip.MainAttributeValue2, 10000, Source.Equipment);

                ReadOnlySpan<(Google.Protobuf.ByteString Type, uint Value)> mainSubs =
                [
                    (mainEquip.SubAttributeType1, mainEquip.SubAttributeBaseValue1),
                    (mainEquip.SubAttributeType2, mainEquip.SubAttributeBaseValue2),
                    (mainEquip.SubAttributeType3, mainEquip.SubAttributeBaseValue3)
                ];
                for (var idx = 0; idx < mainSubs.Length; idx++)
                {
                    var (type, value) = mainSubs[idx];
                    if (type.IsEmpty || value == 0) continue;
                    var refineId = idx < mainEquip.SubAttributeRefineID.Count ? mainEquip.SubAttributeRefineID[idx] : 0u;
                    var refineLv = idx < tmpMain.RefineLevel.Count ? tmpMain.RefineLevel[idx] : 0u;
                    var scale = _mainEquipRefine.GetValueOrDefault((refineId, refineLv), 10000u);
                    AddScaled(type.ToStringUtf8(), value, scale, Source.Equipment);
                }

                var seenEnchants = new HashSet<uint>();
                var slotLimit = Math.Min(4, tmpMain.EnchantID.Count);
                for (var slot = 0; slot < slotLimit; slot++)
                {
                    var enchantId = tmpMain.EnchantID[slot];
                    if (enchantId == 0 || !seenEnchants.Add(enchantId) ||
                        !_tables.TryGet<P_MainEquipmentEnchantTable>(enchantId, out var enchant))
                        continue;
                    var enchantLv = slot < tmpMain.EnchantLevel.Count ? tmpMain.EnchantLevel[slot] : 0u;
                    var factor = enchant.UpgradeID != 0
                        ? _enchantFactors.GetValueOrDefault((enchant.UpgradeID, enchantLv), 10000u)
                        : 10000u;
                    var attrCount = Math.Min(enchant.AttributeType.Count, enchant.AttributeValue.Count);
                    for (var i = 0; i < attrCount; i++)
                    {
                        var scaledCfg = (long)enchant.AttributeValue[i] * factor / 10000;
                        AddScaled(enchant.AttributeType[i].ToStringUtf8(), scaledCfg, 10000, Source.Equipment);
                    }
                }

                if (!mainEquip.AffixAttributeType.IsEmpty && mainEquip.AffixAttributeValue != 0)
                    AddScaled(mainEquip.AffixAttributeType.ToStringUtf8(), mainEquip.AffixAttributeValue, 10000, Source.Equipment);
            }

            if (trial.SubEquipmentDataIds.Count == 0) return;

            var suitCounts = new Dictionary<uint, int>();
            var suitOrder = new List<uint>();
            foreach (var subDataId in trial.SubEquipmentDataIds)
            {
                if (subDataId == 0 ||
                    !_tables.TryGet<P_TmpSubEquipmentTable>(subDataId, out var tmpSub) ||
                    !_tables.TryGet<P_SubEquipmentTable>(tmpSub.EquipmentID, out var subEquip) ||
                    !_tables.TryGet<P_SubEquipmentAttrGroupTable>(subEquip.AttributeGroupID, out var group))
                    continue;

                if (subEquip.SuitID != 0)
                {
                    if (!suitCounts.TryGetValue(subEquip.SuitID, out var count))
                    {
                        suitOrder.Add(subEquip.SuitID);
                        suitCounts[subEquip.SuitID] = 1;
                    }
                    else
                    {
                        suitCounts[subEquip.SuitID] = count + 1;
                    }
                }

                var rare = _equipRare.GetValueOrDefault(subEquip.ID, -1);
                ReadOnlySpan<(Google.Protobuf.ByteString Type, uint Value)> subMains =
                [
                    (group.MainAttributeType1, group.MainAttributeValue1),
                    (group.MainAttributeType2, group.MainAttributeValue2)
                ];
                for (var idx = 0; idx < subMains.Length; idx++)
                {
                    var (type, value) = subMains[idx];
                    if (type.IsEmpty || value == 0 || idx >= group.MainAttributeScaleID.Count) continue;
                    var scaleId = group.MainAttributeScaleID[idx];
                    var scale = _subEquipScales.GetValueOrDefault((scaleId, rare, subEquip.EquipmentLevel), 10000u);
                    AddScaled(type.ToStringUtf8(), value, scale, Source.Equipment);
                }

                ReadOnlySpan<(Google.Protobuf.ByteString Type, uint Value)> subSubs =
                [
                    (group.SubAttributeType1, group.SubAttributeBaseValue1),
                    (group.SubAttributeType2, group.SubAttributeBaseValue2),
                    (group.SubAttributeType3, group.SubAttributeBaseValue3)
                ];
                for (var idx = 0; idx < subSubs.Length; idx++)
                {
                    var (type, value) = subSubs[idx];
                    if (type.IsEmpty || value == 0) continue;
                    var refineId = idx < group.SubAttributeRefineID.Count ? group.SubAttributeRefineID[idx] : 0u;
                    var refineLv = idx < tmpSub.RefineLevel.Count ? tmpSub.RefineLevel[idx] : 0u;
                    var scale = _mainEquipRefine.GetValueOrDefault((refineId, refineLv), 10000u);
                    AddScaled(type.ToStringUtf8(), value, scale, Source.Equipment);
                }
            }

            foreach (var suitId in suitOrder)
            {
                var pieceCount = suitCounts[suitId];
                if (!_tables.TryGet<P_SubEquipmentSuitTable>(suitId, out var suit)) continue;
                var active = false;
                var limit = Math.Min(suit.PieceCount.Count, suit.AffixID.Count);
                for (var i = 0; i < limit; i++)
                {
                    if (suit.PieceCount[i] <= pieceCount)
                    {
                        active = true;
                        break;
                    }
                }
                if (!active) continue;
                var attrCount = Math.Min(suit.AttributeType.Count, suit.AttributeValue.Count);
                for (var i = 0; i < attrCount; i++)
                    AddScaled(suit.AttributeType[i].ToStringUtf8(), suit.AttributeValue[i], 10000, Source.Equipment);
            }
        }

        if (character.MotiveUniqId != 0)
        {
            if (motives == null || !motives.Owned.TryGetValue(character.MotiveUniqId, out var motive))
                throw new RuleViolation(EnmTextCode.EnmTextMotiveUidInvalid);
            AddMotive(motive.MotiveId, motive.BreakLevel, motive.Level, motive.Refine);
        }
        else if (character.Trial is { MotiveId: > 0 } trialMotive)
        {
            AddMotive(trialMotive.MotiveId, trialMotive.MotiveBreakLevel, trialMotive.MotiveLevel,
                trialMotive.MotiveRefine);
        }
        if (character.Trial != null)
            AddTrialEquipment(character.Trial);
        foreach (var (node, level) in character.Talents)
            if (level > 0 && _talentStats.TryGetValue((character.CharacterId, node), out var stat))
                AddScaled(stat.AttributeType.ToStringUtf8(), stat.AttributeValue, 10000, Source.Talent);
        foreach (var point in character.Points)
        {
            var row = _points[(character.CharacterId, point)];
            for (var i = 0; i < row.AttributeType.Count; i++)
                AddScaled(row.AttributeType[i].ToStringUtf8(), row.AttributeValue[i], 10000, Source.Constellation);
        }
        return stats.Values;
    }

    public PBCharacterAttribData Attributes(OwnedCharacter character, MotiveState? motives = null)
    {
        var data = new PBCharacterAttribData { InstId = character.InstId };
        foreach (var stat in Contributions(character, motives))
            data.AttribData.Add(new PBAttribDataElem
            {
                AttribType = stat.AttribType,
                TotalBase = stat.Sources.Sum(x => x.TotalBase),
                TotalMulti = stat.Sources.Sum(x => x.TotalMulti),
                TotalAdd = stat.Sources.Sum(x => x.TotalAdd)
            });
        var maxHpElem = data.AttribData.FirstOrDefault(x => x.AttribType == 101);
        var maxHp = maxHpElem == null
            ? 1
            : Math.Max(1, checked((int)((long)maxHpElem.TotalBase * (10000 + maxHpElem.TotalMulti) / 10000 + maxHpElem.TotalAdd)));
        var defaultHp = character.Trial is { HpRate: > 0 } trial
            ? Math.Max(1, checked((int)((long)maxHp * trial.HpRate / 10000)))
            : maxHp;
        var currentHp = character.CurrentHp is int cur && cur > 0 ? Math.Min(cur, maxHp) : defaultHp;
        if (!data.AttribData.Any(x => x.AttribType == 1001))
            data.AttribData.Add(new PBAttribDataElem { AttribType = 1001, TotalBase = currentHp });
        if (!data.AttribData.Any(x => x.AttribType == 1150))
            data.AttribData.Add(new PBAttribDataElem { AttribType = 1150, TotalBase = Math.Max(0, character.PermanentLiquid) });
        return data;
    }

    internal void NotifyAttributes(GameplayContext context, OwnedCharacter character) =>
        context.Notify(EClientServerCmds.ScOutsideAttribNtf,
            new SC_Outside_Attrib_Ntf { Data = Attributes(character, context.State.Motives) });

    internal void NotifyAttributesBefore(GameplayContext context, OwnedCharacter character) =>
        context.NotifyBefore(EClientServerCmds.ScOutsideAttribNtf,
            new SC_Outside_Attrib_Ntf { Data = Attributes(character, context.State.Motives) });

    private static OwnedCharacter ForDisplay(GameplayContext context, ulong id) =>
        context.Player.TeamSession.Trials.TryGetValue(id, out var trial) ? trial.Character : Require(context, id);

    public SC_Outside_Attrib_Query QueryAttributes(GameplayContext context, CS_Outside_Attrib_Query request)
    {
        IEnumerable<OwnedCharacter> characters = request.InstId.Count == 0
            ? context.State.Characters.Owned.Values
            : request.InstId.Distinct().Select(id => ForDisplay(context, id));
        return new() { Data = { characters.Select(c => Attributes(c, context.State.Motives)) } };
    }

    public SC_Outside_Attrib_Details_Query_Rsp Details(GameplayContext context, CS_Outside_Attrib_Details_Query_Req request)
        => new() { InstId = request.InstId, Data = { Contributions(ForDisplay(context, request.InstId), context.State.Motives) } };
}
