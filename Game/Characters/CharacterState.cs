using System.Text.Json.Serialization;
using Pb.Network;

namespace SilverPalace.Game.Characters;

public sealed record TrialLoadout(
    uint MotiveId,
    uint MotiveLevel,
    uint MotiveBreakLevel,
    uint MotiveRefine,
    uint MainEquipmentDataId,
    IReadOnlyList<uint> SubEquipmentDataIds,
    uint HpRate);

public sealed class CharacterState
{
    public Dictionary<ulong, OwnedCharacter> Owned { get; set; } = [];
    public ulong MainInstanceId { get; set; }
    public int AttributeScale { get; set; }
    public int GuideTarget { get; set; }
    public bool GuideDrawn { get; set; }
    public bool MaterialSwitch { get; set; }
    public HashSet<uint> UnlockedSkins { get; set; } = [];
    public HashSet<int> UnlockedHeadIcons { get; set; } = [];
}

public sealed class OwnedCharacter
{
    public ulong InstId { get; set; }
    public uint CharacterId { get; set; }
    public uint Level { get; set; } = 1;
    public uint Exp { get; set; }
    public uint BreakLevel { get; set; }
    public ulong MotiveUniqId { get; set; }
    public uint SkinId { get; set; }
    public int? CurrentHp { get; set; }
    public int PermanentLiquid { get; set; }
    public uint TemporaryLiquid { get; set; }
    public HashSet<uint> ClaimedBreakLevels { get; set; } = [];
    public Dictionary<uint, uint> Talents { get; set; } = [];
    public List<uint> Points { get; set; } = [];
    [JsonIgnore] public TrialLoadout? Trial { get; set; }

    internal CharacterData Snapshot() => new()
    {
        InstId = InstId, CharacterId = CharacterId, Level = Level, Exp = Exp, BreakLevel = BreakLevel,
        MotiveUniqId = MotiveUniqId, SkinId = SkinId, ClaimedBreakLvs = { ClaimedBreakLevels.Order() }
    };
}
