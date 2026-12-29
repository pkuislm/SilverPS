using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Player;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Characters;

public sealed partial class CharacterService
{
    // DataEnumTypeConfig.UseEffectType. Unlock tokens are consumed on grant.
    private const int AddCharacter = 6, AddEquipment = 13, AddHeadIcon = 24, AddCharacterSkin = 35;

    public bool UnlockItem(GameplayContext ctx, uint id, long amount, EnmItemReason? preciousSource = null)
    {
        if (!_tables.TryGet<P_ItemTable>(id, out var item) || !item.AutoUse ||
            item.UseType is not (AddCharacter or AddCharacterSkin)) return false;
        if (amount < 1 || item.Param.Count != 1) throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        var target = item.Param[0];
        if (item.UseType == AddCharacter)
        {
            var remaining = amount;
            var isNew = Unlock(ctx, target);
            if (isNew) remaining--;
            uint material = 0;
            if (remaining > 0)
            {
                // Local conversion rule: each duplicate becomes one awakening material.
                material = _tables.Get<P_CharacterTable>(target).AwakenItemId;
                ctx.Change(material, remaining, (int)EnmItemReason.EnmItemChangeCharacterConvert);
            }
            if (preciousSource is { } source)
            {
                var award = new PreciousAward { ItemId = id, IsNew = isNew };
                if (remaining > 0)
                    award.RepeatConvert.Add(new ItemIdCount { ItemId = material, Count = checked((uint)remaining) });
                ctx.Notify(Cmd.ScPreciousAwardShowNtf, new SC_Precious_Award_Show_Ntf
                {
                    Source = source,
                    Items = { award }
                });
            }
        }
        else
        {
            if (!_tables.TryGet<P_CharacterSkinTable>(target, out var skin) || skin.UnlockItemID != id)
                throw new RuleViolation(EnmTextCode.EnmTextCharacterSkinNotExist);
            if (!ctx.State.Characters.UnlockedSkins.Add(target))
                throw new RuleViolation(EnmTextCode.EnmTextCharacterSkinAlreadyUnlocked);
            ctx.Notify(Cmd.ScCharacterSkinUnlockNtf, new SC_Character_Skin_Unlock_Ntf { UnlockedSkinIds = { target } });
            UnlockIcons(ctx, skin.UnlockGainItems);
            if (preciousSource is { } skinSource)
            {
                ctx.Notify(Cmd.ScPreciousAwardShowNtf, new SC_Precious_Award_Show_Ntf
                {
                    Source = skinSource,
                    Items = { new PreciousAward { ItemId = id, IsNew = true } }
                });
            }
        }
        return true;
    }

    public bool Unlock(GameplayContext context, uint characterId)
    {
        var roster = context.State.Characters;
        if (roster.Owned.Values.Any(x => x.CharacterId == characterId)) return false;
        var character = Add(roster, characterId);
        var gains = _tables.Get<P_CharacterTable>(characterId).UnlockGainItems;
        var message = new SC_Character_Newcomer_Ntf { Newcomer = character.Snapshot() };
        foreach (var item in gains) message.Items.Add(new ItemIdCount { ItemId = item, Count = 1 });
        context.Notify(Cmd.ScNtfCharacterNewcomer, message);
        UnlockIcons(context, gains);
        NotifyAttributes(context, character);
        return true;
    }

    private int HeadIcon(uint itemId)
    {
        if (!_tables.TryGet<P_ItemTable>(itemId, out var item) || item.UseType != AddHeadIcon ||
            item.Param.Count != 1 || !_tables.TryGet<P_HeadIconTable>(item.Param[0], out _))
            throw new RuleViolation(EnmTextCode.EnmTextParamNotValid);
        return checked((int)item.Param[0]);
    }

    private void UnlockIcons(GameplayContext context, IEnumerable<uint> gains)
    {
        var icons = new SC_Profile_Head_Icon_Unlock_Ntf();
        foreach (var item in gains)
        {
            var id = HeadIcon(item);
            if (context.State.Characters.UnlockedHeadIcons.Add(id)) icons.UnlockedHeadIconList.Add(id);
        }
        if (icons.UnlockedHeadIconList.Count != 0) context.Notify(Cmd.ScProfileHeadIconUnlockNtf, icons);
    }
}
