using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using static Pb.Network.EnmTextCode;

namespace SilverPalace.Game.Characters;

public sealed partial class CharacterService
{
    private readonly Dictionary<(uint Template, uint Node), P_TalentNodeTable> _nodes;
    private readonly Dictionary<(uint Character, uint Node, uint Level), P_TalentSkillContentTable> _skills;
    private readonly Dictionary<(uint Character, uint Node), P_TalentAttributeContentTable> _talentStats;
    private readonly Dictionary<(uint Character, uint Point), P_ConstellationTable> _points;

    public SC_Talent_Query Talents(GameplayContext context, CS_Talent_Query request)
    {
        var result = new SC_Talent_Query();
        foreach (var character in context.State.Characters.Owned.Values)
        {
            var info = new TalentInfo { InstId = character.InstId };
            foreach (var (node, level) in character.Talents.OrderBy(x => x.Key))
                info.Nodes.Add(new TalentNodeInfo { NodeId = node, Level = level });
            result.Infos.Add(info);
        }
        return result;
    }

    public SC_Talent_Level_Up UpgradeTalent(GameplayContext context, CS_Talent_Level_Up request)
    {
        var character = Require(context, request.InstId);
        var id = character.CharacterId;
        var nodeId = request.NodeId;
        if (!_tables.TryGet<P_TalentTemplateTable>(id, out var template, "CharacterID") ||
            !_nodes.TryGetValue((template.TemplateID, nodeId), out var node))
            throw new RuleViolation(EnmTextTalentNodeInvalid);
        if (character.Level < node.UnlockLevel) throw new RuleViolation(EnmTextCharacterLevelLimit);
        if (node.ParentIDList.Any(parent => character.Talents.GetValueOrDefault(parent) == 0))
            throw new RuleViolation(EnmTextTalentParentLocked);

        var level = character.Talents.GetValueOrDefault(nodeId) + 1;
        if (_talentStats.TryGetValue((id, nodeId), out var stat))
        {
            if (level > 1) throw new RuleViolation(EnmTextTalentAlreadyUnlocked);
            Pay(context, stat.ItemIDList, stat.ItemCountList, stat.MoneyCount, EnmItemReason.EnmItemChangeTalent);
        }
        else
        {
            if (!_skills.TryGetValue((id, nodeId, level), out var skill))
                throw new RuleViolation(level > 1 ? EnmTextTalentMaxLevel : EnmTextTalentContentInvalid);
            if (character.BreakLevel < skill.BreakLevel) throw new RuleViolation(EnmTextTalentBreakLevelLimit);
            Pay(context, skill.ItemIDList, skill.ItemCountList, skill.MoneyCount, EnmItemReason.EnmItemChangeTalent);
        }
        character.Talents[nodeId] = level;
        if (stat != null) NotifyAttributes(context, character);
        return new() { InstId = character.InstId, NodeInfo = new TalentNodeInfo { NodeId = nodeId, Level = level } };
    }

    private static ConstellationElem Constellation(OwnedCharacter character) =>
        new() { UniqueId = character.InstId, Points = { character.Points } };

    public SC_Constellation_Query_Rsp Constellations(GameplayContext context, CS_Constellation_Query_Req request) =>
        new() { ConstellationElems = { context.State.Characters.Owned.Values.Select(Constellation) } };

    public SC_Constellation_Active_Rsp Activate(GameplayContext context, CS_Constellation_Active_Req request)
    {
        var character = Require(context, request.UniqueId);
        if (!_points.TryGetValue((character.CharacterId, request.Point), out var point))
            throw new RuleViolation(EnmTextParamNotValid);
        if (character.Points.Contains(request.Point)) throw new RuleViolation(EnmTextConstellationPointAlreadyActive);
        if (request.Point != character.Points.Count + 1) throw new RuleViolation(EnmTextConstellationPrePointNotActive);
        var item = _tables.Get<P_CharacterTable>(character.CharacterId).AwakenItemId;
        if (item == 0 || context.Count(item) < 1) throw new RuleViolation(EnmTextItemNotEnough);
        context.Change(item, -1, (int)EnmItemReason.EnmItemChangeActiveConstellationPoint);
        character.Points.Add(request.Point);
        if (point.AttributeType.Count > 0) NotifyAttributes(context, character);
        return new() { ConstellationElem = Constellation(character) };
    }

    public SC_Character_Guide_Book_Rsp Guide(GameplayContext context, CS_Character_Guide_Book_Req request) =>
        new()
        {
            CharacterId = context.State.Characters.GuideTarget,
            MaterialSwitchState = context.State.Characters.MaterialSwitch
        };

    public SC_Change_Guiding_Character_Rsp SetGuide(GameplayContext context, CS_Change_Guiding_Character_Req request)
    {
        if (request.CharacterId != 0 && !_tables.TryGet<P_CharacterTable>(request.CharacterId, out _))
            throw new RuleViolation(EnmTextCharacterNotExist);
        context.State.Characters.GuideTarget = request.CharacterId;
        return new() { CharacterId = request.CharacterId };
    }

    public SC_Change_Material_Switch_Rsp SetSwitch(GameplayContext context, CS_Change_Material_Switch_Req request)
    {
        context.State.Characters.MaterialSwitch = request.MaterialSwitchState;
        return new() { MaterialSwitchState = request.MaterialSwitchState };
    }

    public SC_Character_Change_Skin_Rsp ChangeSkin(GameplayContext context, CS_Character_Change_Skin_Req request)
    {
        var character = Require(context, request.InstId);
        if (request.SkinId != 0)
        {
            if (!_tables.TryGet<P_CharacterSkinTable>(request.SkinId, out var skin) ||
                skin.CharacterID != character.CharacterId)
                throw new RuleViolation(EnmTextCharacterSkinNotExist);
            if (!context.State.Characters.UnlockedSkins.Contains(request.SkinId))
                throw new RuleViolation(EnmTextCharacterSkinNotUnlock);
        }
        character.SkinId = request.SkinId;
        return new() { InstId = character.InstId, SkinId = character.SkinId };
    }

    public SC_Character_Heal_Res HealAll(GameplayContext context, CS_Character_Heal_Req request)
    {
        foreach (var character in context.State.Characters.Owned.Values)
        {
            character.CurrentHp = null;
            NotifyAttributes(context, character);
        }
        return new SC_Character_Heal_Res { Result = 0 };
    }
}
