using System.Text;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Resource;
using Code = Pb.Network.EnmTextCode;
using Limit = Pb.Network.EnmSizeLimit;

namespace SilverPalace.Game.Teams;

public sealed partial class TeamService(ITableManager tables, CharacterService characters)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const uint MaxMembers = (uint)Limit.MaxCharacterTeamMembers;
    private const uint MaxTeams = (uint)Limit.MaxCharacterTeams;

    public void Initialize(GameplayState state)
    {
        if (state.Teams.Normal.Count != 0) return;
        var roster = state.Characters;
        var initial = tables.Get<S_PlayerIniTable>(1);
        var first = new SavedTeam { Id = 1 };
        foreach (var id in initial.TeamInfo)
        {
            var owned = roster.Owned.Values.SingleOrDefault(c => c.CharacterId == id);
            // The starter template may already have changed to the selected protagonist.
            if (owned == null && id == initial.CharacterId.FirstOrDefault())
                owned = roster.Owned.GetValueOrDefault(roster.MainInstanceId);
            if (owned == null || first.Members.Count >= MaxMembers ||
                first.Members.Values.Any(m => m.Instance == owned.InstId))
                throw new InvalidDataException($"Invalid starter team member {id}.");
            first.Members.Add((uint)first.Members.Count + 1, new(owned.InstId, []));
        }
        if (first.Members.Count == 0)
            first.Members.Add(1, new(roster.Owned[roster.MainInstanceId].InstId, []));
        state.Teams.Normal.Add(1, first);
    }

    private static SavedTeam Normal(TeamState state, uint id)
    {
        if (id is 0 or > MaxTeams) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
        return state.Normal.GetValueOrDefault(id) ?? new SavedTeam { Id = id };
    }

    private static OwnedCharacter Owned(GameplayState state, ulong id) =>
        state.Characters.Owned.TryGetValue(id, out var character)
            ? character : throw new RuleViolation(Code.EnmTextCharacterNotExist);

    private static TeamData Describe(GameplayState state, SavedTeam saved, TeamSession? session = null)
    {
        var team = new TeamData { TeamId = saved.Id, Name = ByteString.CopyFromUtf8(saved.Name) };
        foreach (var (slot, member) in saved.Members)
        {
            var character = session != null && session.Trials.TryGetValue(member.Instance, out var trial)
                ? trial.Character : Owned(state, member.Instance);
            var data = new TeamMemberData
            {
                MemberSlotId = slot, InstId = member.Instance, CharacterId = character.CharacterId
            };
            foreach (var (index, gem) in member.Gems)
                data.GemSlots.Add(new GemSlotData { GemSlotId = index, GemItemid = gem, GemState = EnmGemStatus.Valid });
            team.MemberData.Add(data);
        }
        return team;
    }

    private CurTeamData Snapshot(GameplayState state, TeamSession session)
    {
        var teams = state.Teams;
        var saved = session.Active ?? Normal(teams, teams.Current);
        var result = new CurTeamData
        {
            TeamType = (int)session.Type, TeamSrc = session.Source.Clone(),
            UsingMemberSlot = session.Active == null ? teams.Foreground : session.Foreground,
            TeamData = Describe(state, saved, session)
        };
        foreach (var member in saved.Members.Values)
        {
            var character = session.Trials.TryGetValue(member.Instance, out var trial)
                ? trial.Character : Owned(state, member.Instance);
            result.AttribData.Add(characters.Attributes(character, state.Motives));
            result.CharacterTemporaryLiquid.Add(new CharacterTemporaryLiquid
            {
                CharaUid = member.Instance, Value = character.TemporaryLiquid
            });
        }
        return result;
    }

    public CurTeamData Current(GameplayContext ctx) => Snapshot(ctx.State, ctx.Player.TeamSession);

    public SC_Character_Teams List(GameplayContext ctx)
    {
        var result = new SC_Character_Teams { CurTeam = Current(ctx) };
        for (uint id = 1; id <= MaxTeams; ++id)
            result.Teams.Add(Describe(ctx.State, Normal(ctx.State.Teams, id)));
        return result;
    }

    private static void CheckSlot(uint slot)
    {
        if (slot is 0 or > MaxMembers) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamMemberIndex);
    }

    private SavedTeam Validate(GameplayContext ctx, TeamData? data)
    {
        if (data == null) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
        if (data.MemberData.Count > MaxMembers) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamMemberIndex);
        var team = new SavedTeam { Id = data.TeamId };
        var occupied = new HashSet<uint>();
        var ids = new HashSet<uint>();
        var gems = new HashSet<uint>();
        foreach (var member in data.MemberData)
        {
            CheckSlot(member.MemberSlotId);
            if (!occupied.Add(member.MemberSlotId))
                throw new RuleViolation(Code.EnmTextCharacterInvalidTeamMemberIndex);
            if (member.InstId == 0 && member.CharacterId == 0 && member.GemSlots.Count == 0) continue;
            var character = Owned(ctx.State, member.InstId);
            if (character.CharacterId != member.CharacterId)
                throw new RuleViolation(Code.EnmTextCharacterNotExist);
            if (!ids.Add(character.CharacterId))
                throw new RuleViolation(Code.EnmTextCharacterTeamMemberDuplicate);
            var equipped = new Dictionary<uint, uint>();
            var slots = new HashSet<uint>();
            foreach (var gem in member.GemSlots)
            {
                if (gem.GemSlotId is 0 or > (uint)Limit.MaxGemSlots || !slots.Add(gem.GemSlotId))
                    throw new RuleViolation(Code.EnmTextCharacterTeamGemSizeNotMatch);
                if (gem.GemItemid == 0 && gem.GemState == EnmGemStatus.Empty) continue;
                if (gem.GemState != EnmGemStatus.Valid)
                    throw new RuleViolation(Code.EnmTextCharacterTeamGemStateInvalid);
                if (!tables.TryGet<P_GemTable>(gem.GemItemid, out var row))
                    throw new RuleViolation(Code.EnmTextCharacterTeamGemNotExist);
                if (ctx.Count(gem.GemItemid) <= 0) throw new RuleViolation(Code.EnmTextCharacterTeamGemNotOwned);
                if (!gems.Add(gem.GemItemid)) throw new RuleViolation(Code.EnmTextCharacterTeamGemDuplicate);
                if (row.ElementLimitType.Count != 0 || row.ElementLimitNum.Count != 0)
                    throw new RuleViolation(Code.EnmTextCharacterTeamGemElementLimit);
                equipped.Add(gem.GemSlotId, gem.GemItemid);
            }
            team.Members.Add(member.MemberSlotId, new(member.InstId, equipped));
        }
        return team;
    }

    private SC_Character_Update_Team Updated(GameplayContext ctx, SavedTeam team, uint resetSlot = 0)
    {
        var state = ctx.State.Teams;
        state.Normal[team.Id] = team;
        var response = new SC_Character_Update_Team
        {
            TeamData = Describe(ctx.State, team), UsingMemberSlot = resetSlot
        };
        if (state.Current == team.Id && ctx.Player.TeamSession.Active == null)
        {
            var current = Current(ctx);
            response.AttribData.Add(current.AttribData);
            response.CharacterTemporaryLiquid.Add(current.CharacterTemporaryLiquid);
        }
        return response;
    }

    public SC_Character_Update_Team Update(GameplayContext ctx, CS_Character_Update_Team request)
    {
        var state = ctx.State.Teams;
        var old = Normal(state, request.TeamData?.TeamId ?? 0);
        var team = Validate(ctx, request.TeamData);
        team.Name = old.Name; // Renames have their own validation and command.
        uint reset = 0;
        if (team.Id == state.Current && !team.Members.ContainsKey(state.Foreground))
        {
            if (team.Members.Count == 0)
                throw new RuleViolation(Code.EnmTextCharacterCannotClearMembersInMainTeam);
            state.Foreground = team.Members.Keys.First();
            if (ctx.Player.TeamSession.Active == null) reset = state.Foreground;
        }
        return Updated(ctx, team, reset);
    }

    public SC_Character_Update_Team Rename(GameplayContext ctx, CS_Character_Update_Team_Name request)
    {
        var team = Normal(ctx.State.Teams, request.TeamId);
        if (request.Name.Length >= (int)Limit.MaxTeamNameLen)
            throw new RuleViolation(Code.EnmTextCharacterTeamNameTooLong);
        string name;
        try { name = Utf8.GetString(request.Name.Span); }
        catch (DecoderFallbackException) { throw new RuleViolation(Code.EnmTextWordCheckFailed); }
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new RuleViolation(Code.EnmTextWordCheckFailed);
        team.Name = name;
        return Updated(ctx, team);
    }

    public SC_Character_Switch_Team Switch(GameplayContext ctx, CS_Character_Switch_Team request)
    {
        var state = ctx.State.Teams;
        var team = Normal(state, request.TeamId);
        if (ctx.Player.TeamSession.Active != null)
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow);
        if (state.Current == team.Id) throw new RuleViolation(Code.EnmTextCharacterTeamNoSwitch);
        if (team.Members.Count == 0) throw new RuleViolation(Code.EnmTextCharacterNoMemberInTargetTeam);
        state.Current = team.Id;
        state.Foreground = team.Members.Keys.First();
        var current = Current(ctx);
        return new SC_Character_Switch_Team
        {
            TeamId = team.Id, UsingMemberSlot = state.Foreground, AttribData = { current.AttribData },
            CharacterTemporaryLiquid = { current.CharacterTemporaryLiquid }
        };
    }

    public SC_Character_Switch_Member SwitchMember(GameplayContext ctx, CS_Character_Switch_Member request)
    {
        var state = ctx.State.Teams;
        var session = ctx.Player.TeamSession;
        var team = session.Active ?? Normal(state, state.Current);
        var slot = request.MemberSlot;
        CheckSlot(slot);
        if (!team.Members.ContainsKey(slot)) throw new RuleViolation(Code.EnmTextCharacterNobodySitAtIndex);
        if (slot == (session.Active == null ? state.Foreground : session.Foreground))
            throw new RuleViolation(Code.EnmTextCharacterTeamMemberNoSwitch);
        if (session.Active == null) state.Foreground = slot;
        else
        {
            ctx.SessionOnly = true;
            ctx.AfterCommit(() => session.Foreground = slot);
        }
        return new SC_Character_Switch_Member { MemberSlot = slot };
    }

    public SC_Switch_Main_Character SwitchMain(GameplayContext ctx, CS_Switch_Main_Character request)
    {
        var state = ctx.State.Teams;
        if (ctx.Player.TeamSession.Active != null)
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotModifyNow);
        if (request.TeamData?.TeamId != state.Current) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
        CheckSlot(request.UsingMemberSlot);
        var team = Validate(ctx, request.TeamData);
        if (!team.Members.TryGetValue(request.UsingMemberSlot, out var selected) ||
            selected.Instance != ctx.State.Characters.MainInstanceId)
            throw new RuleViolation(Code.EnmTextCharacterNotExist);
        team.Name = Normal(state, state.Current).Name;
        state.Normal[state.Current] = team;
        state.Foreground = request.UsingMemberSlot;
        var current = Current(ctx);
        return new SC_Switch_Main_Character
        {
            TeamData = current.TeamData, UsingMemberSlot = state.Foreground, AttribData = { current.AttribData }
        };
    }
}
