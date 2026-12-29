using System.Globalization;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using static Pb.Network.EnmItemReason;
using static Pb.Network.EnmTextCode;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Motives;

public sealed partial class MotiveService
{
    private readonly ITableManager _tables;
    private readonly CharacterService _characters;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, uint> _config;
    private readonly Dictionary<uint, uint> _experience;
    private readonly Dictionary<(int Rare, uint Level), P_MotiveLevelCostTable> _costs;
    private readonly Dictionary<uint, uint> _caps;
    private readonly Dictionary<(uint Template, uint Rank), P_MotiveBreakTemplateTable> _breaks;
    private readonly uint _decomposeLimit;
    private readonly Dictionary<int, (uint Id, uint Count)[]> _decomposeRewards;
    private const int PageSize = 100;

    public MotiveService(ITableManager tables, CharacterService characters, TimeProvider clock)
    {
        _tables = tables;
        _characters = characters;
        _clock = clock;
        _config = Settings(tables);
        _experience = _config.Where(x => x.Key.StartsWith("LevelUpItemID", StringComparison.Ordinal))
            .ToDictionary(x => x.Value, x => tables.Get<P_ItemTable>(x.Value).Param.Single());
        if (_experience.Count == 0 || _experience.ContainsValue(0))
            throw new InvalidDataException("Invalid motive experience item configuration.");
        _costs = tables.Rows<P_MotiveLevelCostTable>().ToDictionary(x => (x.Rare, x.Level));
        _caps = tables.Rows<P_MotiveLevelTemplateTable>().GroupBy(x => x.BreakLevel)
            .ToDictionary(x => x.Key, x => x.Max(r => r.Level));
        _breaks = tables.Rows<P_MotiveBreakTemplateTable>().ToDictionary(x => (x.TemplateID, x.BreakLevel));
        var limit = tables.Rows<P_DecomposeConstTable>().Single(x => x.Key.ToStringUtf8() == "MaxDecomposeCount");
        _decomposeLimit = uint.Parse(limit.Value.ToStringUtf8(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        _decomposeRewards = tables.Rows<P_DecomposeMotiveTable>().ToDictionary(x => checked((int)x.ID),
            x => x.Items.Select(item => ParseReward(item.ToStringUtf8())).ToArray());
    }

    private (uint Id, uint Count) ParseReward(string entry)
    {
        var fields = entry.Split('=');
        if (fields.Length != 2 ||
            !uint.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            !uint.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
            count == 0 || !_tables.TryGet<P_ItemTable>(id, out _))
            throw new InvalidDataException($"Invalid motive decompose reward: {entry}");
        return (id, count);
    }

    private static Dictionary<string, uint> Settings(ITableManager tables) =>
        tables.Rows<P_MotiveConstConfig>().ToDictionary(x => x.Key.ToStringUtf8(),
            x => uint.Parse(x.Value.ToStringUtf8(), CultureInfo.InvariantCulture));

    public bool TryGrant(GameplayContext ctx, uint id, long amount,
        EnmItemReason reason = EnmItemChangeTaskActionAdd)
    {
        if (!_tables.TryGet<P_ItemTable>(id, out var item) || !item.AutoUse || item.UseType != 7) return false;
        if (item.Param.Count != 1 || !_tables.TryGet<P_MotiveTable>(item.Param[0], out var template))
            throw new RuleViolation(EnmTextMotiveConfInvalid);
        var state = ctx.State.Motives;
        if (amount <= 0) throw new RuleViolation(EnmTextParamNotValid);
        if (amount > (int)EnmSizeLimit.MaxMotiveElemNum - state.Owned.Count) throw new RuleViolation(1018);
        var claim = (ulong)_clock.GetUtcNow().ToUnixTimeMilliseconds();
        var added = new SC_Motive_Add_Ntf { Reason = reason };
        for (long i = 0; i < amount; ++i)
        {
            ulong uid;
            ulong motiveClaim = claim;
            bool motiveLocked = template.Rare >= _config["AutoLockRare"];
            if (Diagnostics.Replay.ReplayRngContext.Current?.TryTakeMotive(
                    template.ID, out var syncedUid, out var syncedClaim, out var syncedLocked) == true &&
                syncedUid != 0 && !state.Owned.ContainsKey(syncedUid))
            {
                uid = syncedUid;
                if (syncedUid > state.LastId) state.LastId = syncedUid;
                if (syncedClaim > 0) motiveClaim = syncedClaim;
                if (syncedLocked.HasValue) motiveLocked = syncedLocked.Value;
            }
            else
            {
                uid = checked(++state.LastId);
            }
            var motive = new OwnedMotive
            {
                Uid = uid, MotiveId = template.ID, ClaimTime = motiveClaim,
                Level = _config["LevelMin"], BreakLevel = _config["BreakLevelMin"],
                Refine = _config["RefineMin"], Locked = motiveLocked
            };
            state.Owned.Add(motive.Uid, motive);
            added.MotiveElems.Add(motive.Snapshot());
        }
        ctx.Notify(Cmd.ScMotiveAddNtf, added);
        return true;
    }

    private static OwnedMotive Get(GameplayContext ctx, ulong uid) =>
        ctx.State.Motives.Owned.GetValueOrDefault(uid) ?? throw new RuleViolation(EnmTextMotiveUidInvalid);

    private static OwnedCharacter? Wearer(GameplayContext ctx, ulong uid) =>
        ctx.State.Characters.Owned.Values.FirstOrDefault(c => c.MotiveUniqId == uid);

    private void Changed(GameplayContext ctx, OwnedMotive weapon, EnmItemReason reason, bool refresh = true)
    {
        ctx.Notify(Cmd.ScMotiveAddNtf, new SC_Motive_Add_Ntf { Reason = reason, MotiveElems = { weapon.Snapshot() } });
        if (refresh && Wearer(ctx, weapon.Uid) is { } character) _characters.NotifyAttributes(ctx, character);
    }

    public SC_Motive_Query Query(GameplayContext ctx, CS_Motive_Query request)
    {
        var state = ctx.State.Motives;
        var pages = (uint)Math.Max(1, (state.Owned.Count + PageSize - 1) / PageSize);
        if (request.Page == 0 || request.Page > pages) throw new RuleViolation(EnmTextParamNotValid);
        var result = new SC_Motive_Query { PageCur = request.Page, PageMax = pages };
        result.MotiveElems.Add(state.Owned.Values.OrderBy(x => x.Uid)
            .Skip(((int)request.Page - 1) * PageSize).Take(PageSize).Select(x => x.Snapshot()));
        if (request.Page == 1) result.UnlockedSkinIds.Add(state.Skins.Order());
        return result;
    }

    private void SetEquipment(GameplayContext ctx, ulong inst, ulong uid, bool equip)
    {
        var weapon = Get(ctx, uid);
        var character = ctx.State.Characters.Owned.GetValueOrDefault(inst)
            ?? throw new RuleViolation(EnmTextCharacterNotExist);
        if (equip)
        {
            if (Wearer(ctx, uid) != null) throw new RuleViolation(EnmTextMotiveAlearyEquiped);
            var template = _tables.Get<P_MotiveTable>(weapon.MotiveId);
            if (template.Identity != 0 && _tables.Get<P_CharacterTable>(character.CharacterId).IdentityType != template.Identity)
                throw new RuleViolation(EnmTextCharacterIdentityInvalid);
        }
        else if (character.MotiveUniqId != uid) throw new RuleViolation(EnmTextMotiveUidInvalid);
        character.MotiveUniqId = equip ? uid : 0;
        ctx.Notify(Cmd.ScNtfCharacterUpdate, new SC_Character_Update_Ntf { Characters = { character.Snapshot() } });
        _characters.NotifyAttributes(ctx, character);
    }

    public SC_Motive_Equip Equip(GameplayContext ctx, CS_Motive_Equip request)
    {
        SetEquipment(ctx, request.InstId, request.MotiveUniqId, true);
        return new() { InstId = request.InstId, MotiveUniqId = request.MotiveUniqId };
    }

    public SC_Motive_Unequip Unequip(GameplayContext ctx, CS_Motive_Unequip request)
    {
        SetEquipment(ctx, request.InstId, request.MotiveUniqId, false);
        return new() { InstId = request.InstId, MotiveUniqId = request.MotiveUniqId };
    }

    public SC_Motive_Lock Lock(GameplayContext ctx, CS_Motive_Lock request)
    {
        var weapon = Get(ctx, request.MotiveUniqId);
        weapon.Locked = request.LockState;
        Changed(ctx, weapon, EnmItemChangeMotiveLockOrUnlock, false);
        return new() { MotiveUniqId = weapon.Uid, LockState = weapon.Locked };
    }

    public SC_Motive_Change_Skin_Rsp Skin(GameplayContext ctx, CS_Motive_Change_Skin_Req request)
    {
        var weapon = Get(ctx, request.MotiveUniqId);
        if (request.SkinId != 0)
        {
            if (!_tables.TryGet<P_MotiveSkinTable>(request.SkinId, out var skin) ||
                skin.MotiveID != 0 && skin.MotiveID != weapon.MotiveId)
                throw new RuleViolation(EnmTextMotiveSkinNotMatch);
            if (skin.MotiveID == 0 && !ctx.State.Motives.Skins.Contains(skin.ID))
                throw new RuleViolation(EnmTextMotiveSkinNotUnlock);
            if (skin.MotiveID != 0 && weapon.BreakLevel < _config["SkinRewardBreakLevel"])
                throw new RuleViolation(EnmTextMotiveSkinBreakNotEnough);
        }
        weapon.SkinId = request.SkinId;
        return new() { MotiveUniqId = weapon.Uid, SkinId = weapon.SkinId };
    }
}
