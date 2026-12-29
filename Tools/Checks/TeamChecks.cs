using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static async Task CheckTeams(Client client, MongoPlayerStore store, ulong role, ResourceCatalog resources)
    {
        var list = await client.Request(10120, new CS_Character_Teams(), 10121, SC_Character_Teams.Parser);
        var roster = store.LoadGameplay((long)role).State!.Characters;
        var main = roster.Owned[roster.MainInstanceId];
        var first = list.CurTeam;
        Check(list.Result == 0 && first.TeamData.MemberData.Any(m => m.MemberSlotId == first.UsingMemberSlot &&
              m.InstId == main.InstId && m.CharacterId == main.CharacterId) &&
              first.AttribData.Any(a => a.InstId == main.InstId && a.AttribData.Count > 0) &&
              first.CharacterTemporaryLiquid.Any(a => a.CharaUid == main.InstId), "Starter team is missing character data");

        TeamMemberData Hero(uint slot) => new()
        {
            InstId = main.InstId, CharacterId = main.CharacterId, MemberSlotId = slot
        };
        Task<SC_Character_Update_Team> Edit(TeamData data) => client.Request(10108,
            new CS_Character_Update_Team { TeamData = data }, 10109, SC_Character_Update_Team.Parser);
        Task<SC_Character_Switch_Team> Switch(uint id) => client.Request(10110,
            new CS_Character_Switch_Team { TeamId = id }, 10111, SC_Character_Switch_Team.Parser);
        Task<SC_Character_Switch_Member> Foreground(uint slot) => client.Request(10112,
            new CS_Character_Switch_Member { MemberSlot = slot }, 10113, SC_Character_Switch_Member.Parser);

        var revision = store.LoadGameplay((long)role).View.Revision;
        var forged = Hero(1);
        forged.InstId = ulong.MaxValue;
        Check((await Edit(new TeamData { TeamId = 16, MemberData = { Hero(1) } })).Result == 1104 &&
              (await Edit(new TeamData { TeamId = 1, MemberData = { forged } })).Result == 1102 &&
              (await Edit(new TeamData { TeamId = 1, MemberData = { Hero(1), Hero(2) } })).Result == 1118 &&
              (await Edit(new TeamData { TeamId = 1 })).Result == 1112 &&
              (await Switch(2)).Result == 1111 &&
              (await Foreground(1)).Result == 1106 &&
              (await Foreground(0)).Result == 1105 &&
              store.LoadGameplay((long)role).View.Revision == revision, "Invalid edits affected the saved team");

        var tooLong = await client.Request(10122, new CS_Character_Update_Team_Name
            { TeamId = 2, Name = ByteString.CopyFromUtf8(new string('名', 15)) }, 10109, SC_Character_Update_Team.Parser);
        Check(tooLong.Result == 1114, "Team name byte limit was ignored");
        var renamed = await client.Request(10122, new CS_Character_Update_Team_Name
            { TeamId = 2, Name = ByteString.CopyFromUtf8("远行") }, 10109, SC_Character_Update_Team.Parser);
        var alternate = new TeamData { TeamId = 2, Name = ByteString.CopyFromUtf8("忽略"), MemberData = { Hero(2) } };
        var updated = await Edit(alternate);
        Check(renamed.Result == 0 && updated.Result == 0 && updated.TeamData.Name.ToStringUtf8() == "远行" &&
              updated.AttribData.Count == 0 && (await Switch(2)) is { Result: 0, UsingMemberSlot: 2 },
            "Updating a preset changed its name or failed to switch");
        var moved = await Edit(new TeamData { TeamId = 2, MemberData = { Hero(4) } });
        Check(moved is { Result: 0, UsingMemberSlot: 4 } && (await Foreground(1)).Result == 1113,
            "Vacated foreground slot did not follow the new lineup");
        var companion = roster.Owned.Values.SingleOrDefault(c => c.CharacterId == 1006)
            ?? throw new InvalidOperationException("Main quest did not unlock companion 1006");
        var partner = new TeamMemberData { MemberSlotId = 1, InstId = companion.InstId, CharacterId = companion.CharacterId };
        var joined = await Edit(new TeamData { TeamId = 2, MemberData = { partner, Hero(4) } });
        Check(joined.Result == 0 && joined.AttribData.Any(a => a.InstId == companion.InstId && a.AttribData.Count > 0) &&
              (await Foreground(1)) is { Result: 0, MemberSlot: 1 }, "Could not put quest companion 1006 in front");
        var switched = await client.Request(10149, new CS_Character_Cur_Team_Req(), 10150, SC_Character_Cur_Team_Rsp.Parser);
        Check(switched.Result == 0 && switched.CurTeam.UsingMemberSlot == 1 &&
              switched.CurTeam.TeamData.MemberData.Any(m => m.MemberSlotId == 1 && m.InstId == companion.InstId),
            "Foreground switch did not activate the quest companion");
        var returned = await client.Request(10130, new CS_Switch_Main_Character
        {
            TeamData = new TeamData { TeamId = 2, MemberData = { partner, Hero(3) } }, UsingMemberSlot = 3
        }, 10131, SC_Switch_Main_Character.Parser);
        Check(returned is { Result: 0, UsingMemberSlot: 3 } && returned.TeamData.Name == renamed.TeamData.Name &&
              returned.TeamData.MemberData.Any(m => m.MemberSlotId == 3 && m.InstId == main.InstId) &&
              returned.TeamData.MemberData.Any(m => m.MemberSlotId == 1 && m.InstId == companion.InstId),
            "Return to protagonist lost the team name or members");

        var dungeon = resources.Tables.Rows<P_RepeatableDungeonsTable>().First(r => r.TmpTeamID == 0);
        var preset = new TmpTeamData { TeamSrc = new TeamSrc { Src = dungeon.ID }, TeamData = alternate };
        var batch = new CS_Character_Update_Tmp_Team { TeamType = (int)EnmTmpTeamType.Dungeon, TmpTeamData = { preset } };
        var saved = await client.Request(10124, batch, 10125, SC_Character_Update_Tmp_Team.Parser);
        Check(saved is { Result: 0, TmpTeamData.Count: 1 }, "Could not save a dungeon preset");
        preset.TeamData.MemberData[0].MemberSlotId = 4;
        batch.TmpTeamData.Add(new TmpTeamData { TeamSrc = new TeamSrc { Src = ulong.MaxValue }, TeamData = alternate });
        Check((await client.Request(10124, batch, 10125, SC_Character_Update_Tmp_Team.Parser)).Result != 0,
            "Preset with missing source accepted");
        var read = await client.Request(10126, new CS_Character_Tmp_Team_Query
            { TeamType = batch.TeamType, TeamSrc = { preset.TeamSrc } }, 10127, SC_Character_Tmp_Team_Query.Parser);
        Check(read.Result == 0 && read.TmpTeamData.Single().TeamData.MemberData.Single().MemberSlotId == 2,
            "Part of an invalid batch was committed");

        SC_TmpCharacter_Add_Ntf? added = null;
        var active = await client.Request(10132, new CS_Set_Tmp_Team_Req
            { TeamType = (int)EnmTmpTeamType.World, TeamSrc = new TeamSrc { Src = 5 } }, 10133, SC_Set_Tmp_Team_Rsp.Parser,
            onPush: pkg =>
            {
                if (pkg.Head.Cmd == 23302) added = SC_TmpCharacter_Add_Ntf.Parser.ParseFrom(pkg.Body);
            });
        Check(active.Result == 0 && active.CurTeam.TeamData.MemberData.Count > 1 && added != null, $"Trial setup failed ({active.Result})");
        var trials = await client.Request(23300, new CS_TmpCharacter_List_Req(), 23301, SC_TmpCharacter_List_Rsp.Parser);
        Check(added!.List.SequenceEqual(trials.List) && (await Foreground(2)).Result == 0,
            "Trial character list or foreground switch did not match the active team");
        var stolen = active.CurTeam.TeamData.Clone();
        stolen.TeamId = 2;
        Check((await Edit(stolen)).Result == 1102, "Trial character entered the permanent roster");
        SC_TmpCharacter_Del_Ntf? deleted = null;
        var exit = await client.Request(10132, new CS_Set_Tmp_Team_Req(), 10133, SC_Set_Tmp_Team_Rsp.Parser,
            onPush: pkg =>
            {
                if (pkg.Head.Cmd == 23303) deleted = SC_TmpCharacter_Del_Ntf.Parser.ParseFrom(pkg.Body);
            });
        Check(exit.Result == 0 && exit.CurTeam.UsingMemberSlot == 3 &&
              deleted != null && deleted.List.SequenceEqual(added.List.Select(m => m.InstId)),
            "Trial exit did not restore the ordinary team");
    }

    private static async Task VerifyTeams(Client client)
    {
        var restored = await client.Request(10149, new CS_Character_Cur_Team_Req(), 10150, SC_Character_Cur_Team_Rsp.Parser);
        Check(restored.Result == 0 && restored.CurTeam is { UsingMemberSlot: 3, TeamType: 0, TeamData.TeamId: 2 } &&
              restored.CurTeam.TeamData.Name.ToStringUtf8() == "远行" &&
              restored.CurTeam.TeamData.MemberData.Any(m => m.MemberSlotId == 1 && m.CharacterId == 1006) &&
              restored.CurTeam.TeamData.MemberData.Any(m => m.MemberSlotId == 3 && m.CharacterId is 1001 or 1002),
            "Restart lost the current team or its quest companion");
    }
}
