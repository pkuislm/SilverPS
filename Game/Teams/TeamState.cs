using Pb.Network;
using SilverPalace.Game.Characters;

namespace SilverPalace.Game.Teams;

public sealed class TeamState
{
    public uint Current { get; set; } = 1;
    public uint Foreground { get; set; } = 1;
    public Dictionary<uint, SavedTeam> Normal { get; set; } = [];
    public List<TemporaryPreset> Presets { get; set; } = [];
}

public sealed class SavedTeam
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public SortedDictionary<uint, TeamMember> Members { get; set; } = [];
}

public sealed record TeamMember(ulong Instance, Dictionary<uint, uint> Gems);
public sealed record TemporaryPreset(int Type, ulong Source, ulong Extension, SavedTeam Team);

// Trial instances and their selected slot belong to this visit only.
public sealed class TeamSession
{
    internal EnmTmpTeamType Type { get; init; }
    internal TeamSrc Source { get; init; } = new();
    internal SavedTeam? Active { get; init; }
    internal uint Foreground { get; set; } = 1;
    internal Dictionary<ulong, (uint Template, OwnedCharacter Character)> Trials { get; } = [];
}
