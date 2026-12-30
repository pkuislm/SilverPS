using System.Globalization;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using Cmd = Pb.Network.EClientServerCmds;
using Code = Pb.Network.EnmTextCode;
using Kind = Pb.Network.EnmTmpTeamType;

namespace SilverPalace.Game.Teams;

public sealed partial class TeamService
{
    private const int MaxPresets = (int)EnmSizeLimit.MaxTmpTeamLen;

    private static bool Editable(int type) => (Kind)type is Kind.Dungeon or Kind.Wanted or Kind.Abyss;

    private void CheckSource(int type, TeamSrc? key)
    {
        if (key == null || key.Src == 0) throw new RuleViolation(Code.EnmTextParamNotValid);
        var valid = (Kind)type switch
        {
            Kind.Dungeon => (key.Src <= uint.MaxValue &&
                             tables.TryGet<P_DungeonsTypeTable>((uint)key.Src, out var dt) &&
                             dt.DungeonTeamType == 2) ||
                            (tables.TryGet<P_RepeatableDungeonsTable>(key.Src, out var dungeon) &&
                             dungeon.TmpTeamID == 0),
            Kind.Wanted => tables.TryGet<P_WantedPosterTable>(key.Src, out _),
            Kind.Abyss => tables.TryGet<P_AbyssLayerTable>(key.Src, out _),
            _ => false
        };
        if (!valid) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
    }

    private static TmpTeamData PresetInfo(GameplayState state, TemporaryPreset preset) => new()
    {
        TeamSrc = new TeamSrc { Src = preset.Source, SrcExt = preset.Extension },
        TeamData = Describe(state, preset.Team)
    };

    private TemporaryPreset SavePreset(GameplayContext ctx, int type, TmpTeamData? data, bool onlyGems)
    {
        if (data?.TeamSrc == null || data.TeamData == null)
            throw new RuleViolation(Code.EnmTextParamNotValid);
        var key = data.TeamSrc;
        CheckSource(type, key);
        var presets = ctx.State.Teams.Presets;
        var index = presets.FindIndex(p => p.Type == type && p.Source == key.Src && p.Extension == key.SrcExt);
        var next = Validate(ctx, data.TeamData);
        if (onlyGems)
        {
            if (index < 0) throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
            var last = presets[index].Team;
            if (last.Id != next.Id || last.Members.Count != next.Members.Count ||
                last.Members.Any(p => next.Members.GetValueOrDefault(p.Key)?.Instance != p.Value.Instance))
                throw new RuleViolation(Code.EnmTextCharacterTeamGemSizeNotMatch);
        }
        var preset = new TemporaryPreset(type, key.Src, key.SrcExt, next);
        if (index >= 0) presets[index] = preset;
        else if (presets.Count < MaxPresets) presets.Add(preset);
        else throw new RuleViolation(Code.EnmTextCharacterTeamCannotModifyNow);
        return preset;
    }

    public SC_Character_Update_Tmp_Team UpdateTemporary(GameplayContext ctx, CS_Character_Update_Tmp_Team request)
    {
        if (!Editable(request.TeamType)) throw new RuleViolation(Code.EnmTextCharacterTeamCannotModifyNow);
        if (request.TmpTeamData.Count is 0 or > MaxPresets)
            throw new RuleViolation(Code.EnmTextParamNotValid);
        var result = new SC_Character_Update_Tmp_Team { TeamType = request.TeamType };
        var keys = new HashSet<(ulong, ulong)>();
        foreach (var row in request.TmpTeamData)
        {
            if (row.TeamSrc == null || !keys.Add((row.TeamSrc.Src, row.TeamSrc.SrcExt)))
                throw new RuleViolation(Code.EnmTextParamNotValid);
            var saved = SavePreset(ctx, request.TeamType, row, false);
            result.TmpTeamData.Add(PresetInfo(ctx.State, saved));
        }
        return result;
    }

    public SC_Tmp_Team_Update_Gem_Rsp UpdateGems(GameplayContext ctx, CS_Tmp_Team_Update_Gem_Req request)
    {
        var saved = SavePreset(ctx, (int)request.TeamType, request.TmpTeamData, true);
        return new SC_Tmp_Team_Update_Gem_Rsp
        {
            TeamType = request.TeamType, TmpTeamData = PresetInfo(ctx.State, saved)
        };
    }

    public SC_Character_Tmp_Team_Query QueryTemporary(GameplayContext ctx, CS_Character_Tmp_Team_Query request)
    {
        var type = request.TeamType;
        if (request.TeamSrc.Count > MaxPresets || (!Editable(type) && (Kind)type is not (Kind.World or Kind.Map)))
            throw new RuleViolation(Code.EnmTextParamNotValid);
        var result = new SC_Character_Tmp_Team_Query { TeamType = type };
        var keys = new HashSet<(ulong, ulong)>();
        foreach (var key in request.TeamSrc)
        {
            if (Editable(type)) CheckSource(type, key);
            if (!keys.Add((key.Src, key.SrcExt))) throw new RuleViolation(Code.EnmTextParamNotValid);
        }
        foreach (var preset in ctx.State.Teams.Presets)
            if (preset.Type == type && (keys.Count == 0 || keys.Contains((preset.Source, preset.Extension))))
                result.TmpTeamData.Add(PresetInfo(ctx.State, preset));
        var session = ctx.Player.TeamSession;
        if ((int)session.Type == type && session.Active != null &&
            (keys.Count == 0 || keys.Contains((session.Source.Src, session.Source.SrcExt))))
            result.TmpTeamData.Add(new TmpTeamData
            {
                TeamSrc = session.Source.Clone(), TeamData = Describe(ctx.State, session.Active, session)
            });
        return result;
    }

    public SC_TmpCharacter_List_Rsp Trials(TeamSession session)
    {
        var result = new SC_TmpCharacter_List_Rsp();
        foreach (var (id, trial) in session.Trials)
            result.List.Add(new TmpCharacterData
            {
                InstId = id, TmpCharacterId = trial.Template,
                Source = (uint)EnmTmpCharacterSource.EnmTmpCharaSourceTmpTeam,
                AttribData = { characters.Attributes(trial.Character).AttribData }
            });
        return result;
    }

    public SC_Set_Tmp_Team_Rsp SetTemporary(GameplayContext ctx, CS_Set_Tmp_Team_Req request)
    {
        var type = (Kind)request.TeamType;
        var key = new TeamSrc { Src = request.TeamSrc?.Src ?? 0, SrcExt = request.TeamSrc?.SrcExt ?? 0 };
        var old = ctx.Player.TeamSession;
        if (type == Kind.None && (key.Src != 0 || key.SrcExt != 0))
            throw new RuleViolation(Code.EnmTextParamNotValid);
        var next = type == Kind.None ? new TeamSession() : Configured(ctx, type, key);
        if (old.Type == type && old.Source.Equals(key) && old.Active?.Id == next.Active?.Id)
            throw new RuleViolation(Code.EnmTextCharacterTeamNoSwitch);
        var result = new SC_Set_Tmp_Team_Rsp
        {
            TeamType = request.TeamType, TeamSrc = key.Clone(), CurTeam = Snapshot(ctx.State, next)
        };
        if (old.Trials.Count > 0)
            ctx.NotifyBefore(Cmd.ScTmpCharacterDelNtf, new SC_TmpCharacter_Del_Ntf { List = { old.Trials.Keys } });
        if (next.Trials.Count > 0)
            ctx.NotifyBefore(Cmd.ScTmpCharacterAddNtf, new SC_TmpCharacter_Add_Ntf { List = { Trials(next).List } });
        ctx.SessionOnly = true;
        ctx.AfterCommit(() => ctx.Player.TeamSession = next);
        return result;
    }

    // Client-selectable trials use a configured world team or the current map's story step.
    // Dungeon, wanted and abyss presets need a gameplay instance before they can become active.
    private TeamSession Configured(GameplayContext ctx, Kind type, TeamSrc key)
    {
        if (ctx.Player.CurrentMap is not { } map || ctx.Player.PendingMap != null)
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow);
        if (type is not (Kind.World or Kind.Map) && key.SrcExt != 0)
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow);
        var id = key.Src;
        if (type == Kind.Map && key.Src == map.Id &&
            tables.TryGet<P_MapDataTable>(map.Id, out var scene) &&
            scene.MapTeamId != 0 &&
            tables.TryGet<P_MapTeamTable>(scene.MapTeamId, out var mapTeam))
            id = MapTeam(ctx.State, mapTeam, key.SrcExt);
        else if (type == Kind.World && map.WorldType == 1)
            id = ResolveWorldTrialTeam(map, key);
        else
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow);
        if (id == 0 || !tables.TryGet<P_TmpTeamTable>(id, out var config) ||
            config.TmpCharacters.Count is 0 or > (int)MaxMembers)
            throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
        if (type == Kind.World && key.SrcExt == 0 && config.StepID.Count != 0 &&
            !ctx.State.Quests.Active.Any(q => q.Activated && q.Key.Type == config.TaskType && config.StepID.Contains(q.Step)))
            throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow);
        return BuildSession(ctx.State, type, key, config, ctx.Player.Profile.Gender);
    }

    private TeamSession BuildSession(GameplayState state, Kind type, TeamSrc source, P_TmpTeamTable config, int gender)
    {
        var team = new SavedTeam { Id = config.ID };
        var session = new TeamSession { Type = type, Source = source.Clone(), Active = team };
        foreach (var template in config.TmpCharacters)
        {
            var trial = Trial(state, template, gender);
            if (state.Characters.Owned.ContainsKey(trial.InstId) ||
                !session.Trials.TryAdd(trial.InstId, (template, trial)))
                throw new RuleViolation(Code.EnmTextCharacterTeamMemberDuplicate);
            team.Members.Add((uint)team.Members.Count + 1, new(trial.InstId, []));
        }
        return session;
    }

    private TeamSession? BuildDungeonSession(GameplayState state, P_RepeatableDungeonsTable dungeon, int gender)
    {
        tables.TryGet<P_DungeonsTypeTable>(dungeon.DungeonTypeID, out var dtype);
        if (dungeon.TmpTeamID != 0)
        {
            if (tables.TryGet<P_TmpTeamTable>(dungeon.TmpTeamID, out var config) &&
                config.TmpCharacters.Count is > 0 and <= (int)MaxMembers)
            {
                return BuildSession(state, Kind.DungeonConfig, new TeamSrc { Src = dungeon.DungeonTypeID }, config, gender);
            }
            return null;
        }

        if (dtype is { DungeonTeamType: 2 } &&
            dungeon.MapID != 0 &&
            tables.TryGet<P_MapDataTable>(dungeon.MapID, out var dmap) &&
            dmap.WorldType == 2)
        {
            var preset = state.Teams.Presets.FirstOrDefault(p =>
                             p.Type == (int)Kind.Dungeon && p.Source == dungeon.DungeonTypeID && p.Extension == 0)
                         ?? state.Teams.Presets.FirstOrDefault(p =>
                             p.Type == (int)Kind.Dungeon && p.Source == dungeon.ID && p.Extension == 0);
            var srcTeam = preset != null && preset.Team.Members.Count > 0
                ? preset.Team
                : Normal(state.Teams, state.Teams.Current);
            var activeTeam = new SavedTeam { Id = 0 };
            foreach (var (slot, member) in srcTeam.Members)
            {
                if (state.Characters.Owned.ContainsKey(member.Instance))
                    activeTeam.Members[slot] = new(member.Instance, new Dictionary<uint, uint>(member.Gems));
            }
            if (activeTeam.Members.Count > 0)
            {
                var fg = activeTeam.Members.ContainsKey(1) ? 1u : activeTeam.Members.Keys.First();
                return new TeamSession
                {
                    Type = Kind.Dungeon,
                    Source = new TeamSrc { Src = dungeon.DungeonTypeID },
                    Active = activeTeam,
                    Foreground = fg
                };
            }
        }

        return null;
    }

    public void ActivateDungeonTeam(GameplayContext ctx, ulong dungeonId)
    {
        if (!tables.TryGet<P_RepeatableDungeonsTable>(dungeonId, out var dungeon) || dungeon.TmpTeamID == 0)
            return;
        var next = BuildDungeonSession(ctx.State, dungeon, ctx.Player.Profile.Gender);
        if (next == null) return;
        var old = ctx.Player.TeamSession;
        if (old.Trials.Count > 0)
            ctx.Notify(Cmd.ScTmpCharacterDelNtf, new SC_TmpCharacter_Del_Ntf { List = { old.Trials.Keys } });
        if (next.Trials.Count > 0)
            ctx.Notify(Cmd.ScTmpCharacterAddNtf, new SC_TmpCharacter_Add_Ntf { List = { Trials(next).List } });
        ctx.AfterCommit(() => ctx.Player.TeamSession = next);
    }

    public void SyncMapTrialTeam(GameplayContext ctx, ulong previousMapId, MapEntry target)
    {
        if (ctx.State.ActiveDungeonId != 0 &&
            tables.TryGet<P_RepeatableDungeonsTable>(ctx.State.ActiveDungeonId, out var activeDungeon) &&
            activeDungeon.MapID != 0)
        {
            if (target.Id == activeDungeon.MapID)
            {
                var dungeonSession = BuildDungeonSession(ctx.State, activeDungeon, ctx.Player.Profile.Gender);
                if (dungeonSession != null)
                {
                    var cur = ctx.Player.TeamSession;
                    if (cur.Type == dungeonSession.Type &&
                        cur.Source.Equals(dungeonSession.Source) &&
                        cur.Active?.Id == dungeonSession.Active?.Id &&
                        cur.Trials.Keys.SequenceEqual(dungeonSession.Trials.Keys))
                        return;
                    if (cur.Trials.Count > 0)
                        ctx.Notify(Cmd.ScTmpCharacterDelNtf, new SC_TmpCharacter_Del_Ntf { List = { cur.Trials.Keys } });
                    if (dungeonSession.Trials.Count > 0)
                        ctx.Notify(Cmd.ScTmpCharacterAddNtf, new SC_TmpCharacter_Add_Ntf { List = { Trials(dungeonSession).List } });
                    ctx.AfterCommit(() => ctx.Player.TeamSession = dungeonSession);
                    return;
                }
            }
            else if (previousMapId == activeDungeon.MapID && target.Id != activeDungeon.MapID)
            {
                ctx.State.ActiveDungeonId = 0;
                ctx.State.ActiveDungeonPlayId = 0;
                ctx.State.ActiveDungeonBattleId = 0;
                ctx.AfterCommit(() => ctx.Player.SettledDungeonFinish = null);
            }
        }

        TeamSession? mapSession = null;
        if (tables.TryGet<P_MapDataTable>(target.Id, out var scene) &&
            scene.MapTeamId != 0 &&
            tables.TryGet<P_MapTeamTable>(scene.MapTeamId, out var mapTeam))
        {
            var teamId = MapTeam(ctx.State, mapTeam);
            if (teamId != 0 &&
                tables.TryGet<P_TmpTeamTable>(teamId, out var config) &&
                config.TmpCharacters.Count is > 0 and <= (int)MaxMembers)
            {
                mapSession = BuildSession(ctx.State, Kind.Map, new TeamSrc { Src = target.Id }, config,
                    ctx.Player.Profile.Gender);
            }
        }

        var old = ctx.Player.TeamSession;
        if (mapSession != null)
        {
            if (previousMapId == target.Id && old.Type == Kind.Map && old.Active?.Id == mapSession.Active?.Id)
                return;
            if (old.Trials.Count > 0)
                ctx.Notify(Cmd.ScTmpCharacterDelNtf, new SC_TmpCharacter_Del_Ntf { List = { old.Trials.Keys } });
            if (mapSession.Trials.Count > 0)
                ctx.Notify(Cmd.ScTmpCharacterAddNtf, new SC_TmpCharacter_Add_Ntf { List = { Trials(mapSession).List } });
            ctx.AfterCommit(() => ctx.Player.TeamSession = mapSession);
        }
        else if (previousMapId != target.Id || old.Type is Kind.Dungeon or Kind.DungeonConfig)
        {
            if (old.Trials.Count > 0)
                ctx.Notify(Cmd.ScTmpCharacterDelNtf, new SC_TmpCharacter_Del_Ntf { List = { old.Trials.Keys } });
            ctx.AfterCommit(() => ctx.Player.TeamSession = new());
        }
    }

    private uint ResolveWorldTrialTeam(MapEntry map, TeamSrc key)
    {
        if (key.SrcExt == 0) return checked((uint)key.Src);
        (uint SystemType, ulong MapId, Google.Protobuf.ByteString ObjectParam)? row = key.SrcExt switch
        {
            1 when tables.TryGet<P_TaskPersistentTable_QuestMain>(key.Src, out var q1) =>
                (q1.SystemType, q1.MapID, q1.ObjectParam),
            2 when tables.TryGet<P_TaskPersistentTable_POIQuest>(key.Src, out var q2) =>
                (q2.SystemType, q2.MapID, q2.ObjectParam),
            3 when tables.TryGet<P_TaskPersistentTable_Wanted>(key.Src, out var q3) =>
                (q3.SystemType, q3.MapID, q3.ObjectParam),
            4 when tables.TryGet<P_TaskPersistentTable_DailyTask>(key.Src, out var q4) =>
                (q4.SystemType, q4.MapID, q4.ObjectParam),
            > 4 => throw new RuleViolation(Code.EnmTextCharacterTeamCannotSwitchNow),
            _ => ((uint, ulong, Google.Protobuf.ByteString)?)null
        };
        if (row is not { } found || found.SystemType != 12 ||
            (found.MapId != 0 && found.MapId != map.WorldId && found.MapId != map.Id) ||
            !uint.TryParse(found.ObjectParam.ToStringUtf8(), CultureInfo.InvariantCulture, out var teamId) ||
            teamId == 0)
            throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
        return teamId;
    }

    private static uint MapTeam(GameplayState state, P_MapTeamTable mapTeam, ulong requestedStep = 0)
    {
        if (requestedStep != 0)
        {
            foreach (var overrideRow in mapTeam.StepTmpTeam)
            {
                var fields = overrideRow.ToStringUtf8().Split('=');
                if (fields.Length != 2 || !ulong.TryParse(fields[0], out var step) || !uint.TryParse(fields[1], out var id))
                    throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
                if (step == requestedStep)
                    return id;
            }
        }
        foreach (var overrideRow in mapTeam.StepTmpTeam)
        {
            var fields = overrideRow.ToStringUtf8().Split('=');
            if (fields.Length != 2 || !ulong.TryParse(fields[0], out var step) || !uint.TryParse(fields[1], out var id))
                throw new RuleViolation(Code.EnmTextCharacterInvalidTeamid);
            if (state.Quests.Active.Any(q => q.Key.Type == mapTeam.TaskType && q.Activated && q.Step == step))
                return id;
        }
        return mapTeam.InitTmpTeam;
    }

    private OwnedCharacter Trial(GameplayState state, uint id, int gender = 0)
    {
        if (!tables.TryGet<P_TmpCharacterTable>(id, out var template))
            throw new RuleViolation(Code.EnmTextCharacterNotExist);
        uint characterId = template.CharacterID;
        if (template.GenderAdaptiveType != 0)
        {
            var hasGender = gender is (int)EnmGender.Male or (int)EnmGender.Female;
            var protagonistId = hasGender
                ? characters.ProtagonistCharacterId(gender)
                : Owned(state, state.Characters.MainInstanceId).CharacterId;
            var siblingId = hasGender
                ? characters.SiblingCharacterId(gender)
                : (protagonistId == characters.ProtagonistCharacterId((int)EnmGender.Male)
                    ? characters.ProtagonistCharacterId((int)EnmGender.Female)
                    : characters.ProtagonistCharacterId((int)EnmGender.Male));
            characterId = template.GenderAdaptiveType == 1 ? protagonistId : siblingId;
        }
        var training = tables.Rows<P_TmpTrainingGroupTable>()
            .Where(x => x.GroupID == template.TrainingGroupID && x.WorldLevel <= state.WorldLevel)
            .MaxBy(x => x.WorldLevel);
        if (training == null || !tables.TryGet<P_CharacterTable>(characterId, out _))
            throw new RuleViolation(Code.EnmTextCharacterNotExist);
        var growth = tables.Rows<P_LevelUpTemplateTable>().Where(x => x.Level == training.Level)
            .MinBy(x => x.BreakLevel) ?? throw new RuleViolation(Code.EnmTextCharacterLevelUpConfInvalid);
        var skinId = template.SkinID != 0 &&
                     tables.TryGet<P_CharacterSkinTable>(template.SkinID, out var skin) &&
                     skin.CharacterID == characterId
            ? template.SkinID
            : 0u;
        var trial = new OwnedCharacter
        {
            InstId = (1UL << 32) | id, CharacterId = characterId, Level = training.Level,
            BreakLevel = growth.BreakLevel, SkinId = skinId,
            PermanentLiquid = characters.DefaultTrialPermanentLiquid(characterId)
        };
        if (training.TalentDataID != 0)
        {
            var validNodes = tables.Rows<P_TalentAttributeContentTable>()
                .Where(x => x.CharacterID == characterId)
                .Select(x => x.NodeID)
                .ToHashSet();
            foreach (var talent in tables.Rows<P_TmpTalentTable>()
                         .Where(x => x.DataID == training.TalentDataID && x.Level > 0 && validNodes.Contains(x.NodeID)))
                trial.Talents[talent.NodeID] = talent.Level;
        }
        var constellationCount = training.ConstellationType == 2
            ? (uint)(state.Characters.Owned.Values.FirstOrDefault(c => c.CharacterId == characterId)?.Points.Count ?? 0)
            : training.Constellation;
        if (constellationCount > 0)
        {
            var points = tables.Rows<P_ConstellationTable>()
                .Where(x => x.CharacterID == characterId)
                .Select(x => x.Point)
                .ToHashSet();
            var cap = Math.Min(constellationCount, 6u);
            for (uint point = 1; point <= cap; point++)
                if (points.Contains(point)) trial.Points.Add(point);
        }
        var hpRate = training.HPRate == 0 ? 10000u : training.HPRate;
        var subEquips = new[] { training.SubEquipmentID1, training.SubEquipmentID2, training.SubEquipmentID3, training.SubEquipmentID4 }
            .Where(x => x != 0)
            .ToArray();
        if (training.MotiveDataID != 0 &&
            tables.TryGet<P_TmpMotiveTable>(training.MotiveDataID, out var tmpMotive) &&
            tables.TryGet<P_MotiveTable>(tmpMotive.MotiveID, out _))
        {
            var motiveBreak = tables.Rows<P_MotiveLevelTemplateTable>()
                .Where(x => x.Level == tmpMotive.Level)
                .MinBy(x => x.BreakLevel)?.BreakLevel ?? 0u;
            trial.Trial = new TrialLoadout(tmpMotive.MotiveID, tmpMotive.Level, motiveBreak,
                Math.Max(1u, tmpMotive.Refine), training.MainEquipmentDataID, subEquips, hpRate);
        }
        else
        {
            trial.Trial = new TrialLoadout(0, 0, 0, 0, training.MainEquipmentDataID, subEquips, hpRate);
        }
        return trial;
    }
}
