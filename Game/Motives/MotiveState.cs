using Pb.Network;

namespace SilverPalace.Game.Motives;

public sealed class MotiveState
{
    public ulong LastId { get; set; }
    public Dictionary<ulong, OwnedMotive> Owned { get; set; } = [];
    public HashSet<uint> Skins { get; set; } = [];
}

public sealed class OwnedMotive
{
    public ulong Uid { get; set; }
    public uint MotiveId { get; set; }
    public ulong ClaimTime { get; set; }
    public uint Level { get; set; }
    public uint BreakLevel { get; set; }
    public uint Refine { get; set; }
    public uint Exp { get; set; }
    public bool Locked { get; set; }
    public uint SkinId { get; set; }

    internal CmdMotiveData Snapshot() => new()
    {
        MotiveUniqId = Uid, MotiveId = MotiveId, ClaimTime = ClaimTime, Level = Level,
        BreakLevel = BreakLevel, Refine = Refine, Exp = Exp, LockState = Locked ? 1u : 0u, SkinId = SkinId
    };
}
