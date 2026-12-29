using Google.Protobuf;
using Pb.Network;
using SilverPalace.Database;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Player;
using SilverPalace.Game.Systems;
using SilverPalace.Game.World;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static async Task CheckOfficialCaptureParity(ResourceCatalog resources, MongoPlayerStore store,
        CancellationToken token)
    {
        // 1. Verify BattleDataCipher reproduces official packet #366 byte-for-byte across XXTEA (1), AES-ECB (0), and RC4 (2).
        const ulong capRole = 1004660994UL;
        const uint capWorld = 975u;
        var vectors = new (uint AttrId, string ExpectedBase64, (int Tag, long Value)[] Fields)[]
        {
            (42011, "BheyXuJ389Bjr8JPcl3NtKN/A91Ta4b6+V5OsZt9e2xzivlUVe929aKfRUchKPJVWrk2bolbm0PhmUW9QMq2lwRpzSg0aPtC1EsFcYYOtV4=",
                [(1, 42011001), (2, 42011), (3, 101), (4, 279), (5, 33), (6, 200), (7, 10000), (8, 20), (9, 1350),
                 (27, 999999999), (28, 5), (29, 2000), (31, 6), (32, 5), (33, 2000), (35, 1), (36, 1000), (40, -20000), (41, 2)]),
            (42012, "PfghQb9HlthqoZBPnOF4xApu+oaeD+jgwrv4OYR1+tmdsPdopjyudrYjYSSly44YdPHMLu7vnSm+cpZqxT9cWxYvPnLHqiQe7yy6gMVCsK8=",
                [(1, 42012001), (2, 42012), (3, 101), (4, 279), (5, 33), (6, 200), (7, 10000), (8, 20), (9, 1350),
                 (27, 999999999), (28, 5), (29, 2000), (31, 6), (32, 5), (33, 2000), (35, 1), (36, 1000), (40, -20000), (41, 2)]),
            (17, "itJvxcFv3V88sewbAGXxUT905Jbkn/w8wWwD7R8t8YY1URSmxRWBLfJXYam9r4ZB7Uc=",
                [(1, 17101), (2, 17), (3, 101), (4, 1125), (5, 12), (6, 200), (7, 10000), (8, 20), (9, 1),
                 (27, 999999999), (28, 5), (29, 12), (35, 1), (36, 2000), (41, 2)]),
            (15, "+SbsoMye1ta33DrBqjhrg3TCp2uOFq7+bzkooZJhwLrc3hoBeDiejJUcawXIHLIA",
                [(1, 15101), (2, 15), (3, 101), (4, 7000), (5, 24), (6, 200), (7, 10000), (8, 9999), (9, 10000),
                 (27, 999999999), (28, 5), (29, 60), (35, 1), (36, 2000)]),
        };
        foreach (var (attrId, expected, fields) in vectors)
        {
            var encoded = BattleDataCipher.EncodeRow(fields);
            var cipher = BattleDataCipher.Encrypt(capRole, capWorld, attrId, encoded);
            var actual = Convert.ToBase64String(cipher);
            Check(actual == expected, $"BattleDataCipher vector mismatch for attr {attrId}: {actual}");
            var roundtrip = BattleDataCipher.Decrypt(capRole, capWorld, attrId, cipher);
            Check(roundtrip.SequenceEqual(encoded), $"BattleDataCipher decrypt mismatch for attr {attrId}");
        }

        // 2. Spin up a clean gateway and replay the real client's SDK login + airship sequence.
        var world = new WorldSessions(TimeProvider.System);
        await using var dispatcher = new PlayerDispatcher();
        using var gateway = Gateway(resources, store, dispatcher, world);
        await gateway.StartAsync(token);
        try
        {
            using var conn = await SilverConnection.ConnectAsync("127.0.0.1", gateway.Port, token);
            var c = new Client(conn, token);

            // SDK login with empty Userid and populated ChannelUid/Udid
            var sdkLogin = await c.Request(10001, new CS_Account_Login
            {
                ChannelUid = ByteString.CopyFromUtf8("72ab9820c33b13c47d76bb23b20cdf77"),
                Udid = ByteString.CopyFromUtf8("ddb7554a8a07d459fe0028b7d0e093f7de8e")
            }, 10002, SC_Account_Login.Parser);
            Check(sdkLogin is { Result: 0, WorldId: GameHandlers.ServerWorldId, BriefRole: null } &&
                  sdkLogin.Userid.ToStringUtf8() == "72ab9820c33b13c47d76bb23b20cdf77",
                $"SDK account login failed: {sdkLogin}");

            // Provisional role name longer than MaxNameLen (48 bytes) must succeed
            var longName = ByteString.CopyFromUtf8(new string('A', 60));
            var created = await c.Request(10005, new CS_Create_Role { RoleName = longName, SecondRoleName = longName },
                10006, SC_Create_Role.Parser);
            var roleId = created.BriefRole.RoleId;
            Check(created.Result == 0 && roleId > 0, "SDK long provisional role creation failed");

            // Role login sets UTC+8 timezone offset
            var roleLogin = await c.Bind(roleId);
            Check(roleLogin is { Result: 0, TimeZoneOffsetSeconds: GameHandlers.DefaultTimeZoneOffsetSeconds },
                "SC_Role_Login missing TimeZoneOffsetSeconds=28800");

            // Enter airship 205001001001 and verify GlobalConf + PlayerAttr
            await c.Enter(roleId, 205001001001);
            var fin = await c.Finish(roleId, 205001001001);
            Check(fin.RoleInfo.GlobalConf is
                  {
                      MaxSilverCreatureCost: 100, MaxSilverCreatureNum: 50, UnlockCollectionRange: 3500,
                      MaxBagCell: 100, RewardExpireInterval: 300
                  } &&
                  fin.RoleInfo.GlobalConf.LaunchDate.ToStringUtf8() == "2025-04-24 16:14:00",
                "GlobalConf missing official fields");
            Check(fin.RoleInfo.BaseInfo.PlayerAttr.Any(a => a.AttrType == (int)PlayerAttrType.EnmPlayerAttrSatiety && a.ValueUint32 == 50) &&
                  fin.RoleInfo.BaseInfo.PlayerAttr.Any(a => a.AttrType == (int)PlayerAttrType.EnmPlayerAttrStaminaCur && a.ValueUint32 == 240),
                "RoleBaseInfo missing PlayerAttr Satiety/StaminaCur");

            // Initialize protagonist as Male and confirm owned character, team, profile & icons sync to 1002.
            var named = await c.Request(10020, new CS_Init_Role_Gender_And_Name
            {
                Gender = EnmGender.Male,
                RoleName = ByteString.CopyFromUtf8("男主"),
                SecondRoleName = ByteString.CopyFromUtf8("女主"),
                LanguageId = 1
            }, 10021, SC_Init_Role_Gender_And_Name.Parser, onPush: _ => { });
            Check(named is { Gender: EnmGender.Male, GenderResult: 0, RoleNameResult: 0, NameCode: > 0, NextRenameTime: 0 },
                $"Init male protagonist failed: {named}");
            var charList = await c.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser);
            Check(charList.List.Single().CharacterId == 1002,
                $"Male protagonist character ID expected 1002, got {charList.List.Single().CharacterId}");
            var teamsRsp = await c.Request(10120, new CS_Character_Teams(), 10121, SC_Character_Teams.Parser);
            Check(teamsRsp.CurTeam.TeamData.MemberData.Any(m => m.CharacterId == 1002),
                "Male protagonist team did not sync to 1002");

            // Simulate a stale save whose Owned[1].CharacterId was stuck at 1001, AttributeScale was 0,
            // and CurrentHp was an unscaled 705; confirm auto-heal.
            var staleState = store.LoadGameplay((long)roleId);
            var staleMain = staleState.State!.Characters.Owned[staleState.State.Characters.MainInstanceId];
            staleMain.CharacterId = 1001;
            staleMain.CurrentHp = 705;
            staleState.State.Characters.AttributeScale = 0;
            store.SaveGameplay(staleState.View, staleState.State, new Dictionary<uint, long>(), null);
            var healedList = await c.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser);
            Check(healedList.List.Single().CharacterId == 1002, "Stale protagonist gender save did not self-heal to 1002");

            static void CheckAttribMap(PBCharacterAttribData data, string label,
                (int Type, int Base, int Multi, int Add)[] expected)
            {
                var actual = data.AttribData
                    .ToDictionary(a => a.AttribType, a => (a.TotalBase, a.TotalMulti, a.TotalAdd));
                Check(actual.Count == expected.Length,
                    $"{label}: expected {expected.Length} attributes, got {actual.Count}");
                foreach (var (type, b, m, a) in expected)
                {
                    Check(actual.TryGetValue(type, out var got) && got == (b, m, a),
                        $"{label} attr {type}: expected ({b},{m},{a}), got {got}");
                }
            }

            // Character attributes match official packet #68 for Level 1 protagonist 1002 (and healed HP).
            var attrs = await c.Request(20800, new CS_Outside_Attrib_Query(), 20801, SC_Outside_Attrib_Query.Parser,
                onPush: _ => { });
            var firstChar = attrs.Data.Single();
            CheckAttribMap(firstChar, "Lv1 protagonist #68",
            [
                (101, 7056000, 0, 0),
                (102, 428000, 0, 0),
                (103, 347000, 0, 0),
                (104, 500, 0, 0),
                (105, 5000, 0, 0),
                (113, 10000, 0, 0),
                (1164, 1000000, 0, 0),
                (1149, 10000, 0, 0),
                (1204, 500, 0, 0),
                (1205, 5000, 0, 0),
                (1001, 7056000, 0, 0),
                (1150, 0, 0, 0)
            ]);

            // Task track using 3-digit WorldID (205)
            var track = await c.Request(10322, new CS_Task_Track_Req
            {
                WorldMapId = 205, Task = new TaskIdType { TaskType = 1, TaskId = 10001 }
            }, 10323, SC_Task_Track_Rsp.Parser);
            Check(track is { Result: 0, WorldMapId: 205 }, $"Track by WorldID=205 failed: {track.Result}");

            // Savepoint unlock & sync + NPC pos
            var spUnlock = await c.Request(20000, new CS_SavePoint_Unlock { SavepointId = 20500001 },
                20001, SC_SavePoint_Unlock.Parser);
            var spSync = await c.Request(20005, new CS_SavePoint_Sync { SavepointId = 20500001 },
                20006, SC_SavePoint_Sync.Parser);
            Check(spUnlock is { Result: 0, SavepointId: 20500001 } && spSync is { Result: 0, SavepointId: 20500001 },
                "Savepoint unlock/sync failed");
            var npcPos = await c.Request(24460, new CS_Npc_Pos_Req { MapIds = { 205001001001 } },
                24461, SC_Npc_Pos_Res.Parser);
            var sp20500004 = npcPos.Npcs.Single(n => n.Id == 20500004);
            Check(sp20500004.Pos is { X: -2012, Y: -1647, Z: 4276 }, $"Unexpected NPC pos: {sp20500004.Pos}");

            // Trial team via TaskPersistentTable_QuestMain (100010146, src_ext=1 -> P_TmpTeamTable 12)
            // Official server pushes SC_TmpCharacter_Add_Ntf (23302) BEFORE SC_Set_Tmp_Team_Rsp (10133).
            SC_TmpCharacter_Add_Ntf? preAdded = null;
            var tmpTeam = await c.Request(10132, new CS_Set_Tmp_Team_Req
            {
                TeamType = (int)EnmTmpTeamType.World,
                TeamSrc = new TeamSrc { Src = 100010146, SrcExt = 1 }
            }, 10133, SC_Set_Tmp_Team_Rsp.Parser, onPush: pkg =>
            {
                if (pkg.Head.Cmd == 23302) preAdded = SC_TmpCharacter_Add_Ntf.Parser.ParseFrom(pkg.Body);
            });
            Check(preAdded != null && preAdded.List.Count == 1, "SC_TmpCharacter_Add_Ntf was not pushed before SC_Set_Tmp_Team_Rsp");
            Check(tmpTeam.Result == 0 && tmpTeam.CurTeam.TeamData.TeamId == 12 &&
                  tmpTeam.CurTeam.TeamData.MemberData.Single().CharacterId == 1001 &&
                  tmpTeam.CurTeam.AttribData.Any(a => a.AttribData.Any(e => e.AttribType == 1001 && e.TotalBase > 0) &&
                                                      a.AttribData.Any(e => e.AttribType == 1150)),
                $"TaskPersistent trial team 100010146 failed: {tmpTeam.Result}");
            CheckAttribMap(tmpTeam.CurTeam.AttribData.Single(), "Trial 1009001 #206",
            [
                (101, 19568976, 0, 3528000),
                (102, 2324405, 3230, 805500),
                (103, 1335950, 0, 248000),
                (104, 500, 0, 0),
                (105, 5300, 0, 0),
                (113, 10000, 0, 0),
                (1164, 1000000, 0, 0),
                (1149, 10000, 0, 0),
                (1204, 500, 0, 0),
                (1205, 5000, 0, 0),
                (317, 610, 0, 0),
                (1001, 23096976, 0, 0),
                (1150, 1200000, 0, 0)
            ]);

            // Trial team 13 (100010135): GenderSame -> 1002, GenderRevert -> 1001 for Male protagonist.
            SC_TmpCharacter_Del_Ntf? preDel = null;
            SC_TmpCharacter_Add_Ntf? preAdd13 = null;
            var tmpTeam13 = await c.Request(10132, new CS_Set_Tmp_Team_Req
            {
                TeamType = (int)EnmTmpTeamType.World,
                TeamSrc = new TeamSrc { Src = 100010135, SrcExt = 1 }
            }, 10133, SC_Set_Tmp_Team_Rsp.Parser, onPush: pkg =>
            {
                if (pkg.Head.Cmd == 23303) preDel = SC_TmpCharacter_Del_Ntf.Parser.ParseFrom(pkg.Body);
                else if (pkg.Head.Cmd == 23302) preAdd13 = SC_TmpCharacter_Add_Ntf.Parser.ParseFrom(pkg.Body);
            });
            Check(preDel != null && preAdd13 != null && preAdd13.List.Count == 2,
                "Trial team 13 did not push 23303/23302 before 10133");
            Check(tmpTeam13.Result == 0 && tmpTeam13.CurTeam.TeamData.TeamId == 13 &&
                  tmpTeam13.CurTeam.TeamData.MemberData.Any(m => m.MemberSlotId == 1 && m.CharacterId == 1002) &&
                  tmpTeam13.CurTeam.TeamData.MemberData.Any(m => m.MemberSlotId == 2 && m.CharacterId == 1001),
                $"Trial team 13 gender adaptation failed: {tmpTeam13}");
            (int Type, int Base, int Multi, int Add)[] expected13 =
            [
                (101, 43524744, 0, 10584000),
                (102, 5082323, 4500, 2334500),
                (103, 3348897, 0, 744000),
                (104, 500, 0, 0),
                (105, 5840, 0, 0),
                (113, 10000, 0, 0),
                (1164, 1000000, 0, 0),
                (1149, 10000, 0, 0),
                (1204, 500, 0, 0),
                (1205, 5000, 0, 0),
                (317, 1882, 0, 0),
                (1001, 54108744, 0, 0),
                (1150, 1200000, 0, 0)
            ];
            CheckAttribMap(tmpTeam13.CurTeam.AttribData[0], "Trial 1011001 #404", expected13);
            CheckAttribMap(tmpTeam13.CurTeam.AttribData[1], "Trial 1011002 #405", expected13);

            // Shop 199 (Type=2 item shop) & multi-shop query
            var shop199 = await c.Request(10400, new CS_Shop_Goods { ShopId = 199 }, 10401, SC_Shop_Goods.Parser);
            Check(shop199 is { Result: 0, ShopId: 199, Goods.Count: 4 } &&
                  shop199.Goods.All(g => g.MoneyId == 770002 && g.MoneyNum == 360),
                $"Shop 199 query failed: {shop199}");
            var multiShop = await c.Request(10405, new CS_Multi_Shop_Goods { ShopIds = { 199, 202 } },
                10406, SC_Multi_Shop_Goods.Parser);
            Check(multiShop.Result == 0 && multiShop.ShopInfos.Count == 2, "Multi-shop query failed");

            // Full battle lifecycle + verify switch
            var verifySw = await c.Request(23802, new CS_Battle_Verify_Switch_Query_Req(),
                23803, SC_Battle_Verify_Switch_Query_Rsp.Parser);
            Check(verifySw is { ReportEnabled: false }, "Battle verify switch unexpected");
            var bData = await c.Request(20908, new CS_Get_Battle_Data_Req
            {
                BattleKey = 1,
                PlayData = new PBBattlePlayData
                {
                    Type = 4, Id = 100017601,
                    Monsters = { 4201104, 4201202 },
                    AttrIds = { 42011, 42012, 17, 15 }
                }
            }, 20909, SC_Get_Battle_Data_Rsp.Parser);
            Check(bData is { Result: 0, BattleKey: 1, Data.Count: 4 } && bData.PlayData.AttrIds.Count == 0,
                "SC_Get_Battle_Data_Rsp mismatch");
            foreach (var elem in bData.Data)
            {
                var dec = BattleDataCipher.Decrypt(roleId, GameHandlers.ServerWorldId, elem.AttrId, elem.Data.Span);
                Check(dec.Length > 0, $"Decrypted battle data empty for {elem.AttrId}");
            }
            var enterB = await c.Request(20900, new CS_Enter_Battle
            {
                BattleType = EBattleType.EnmBattleTypeBoss, BattleFieldId = 1000001, BattlePlayId = 100017601
            }, 20901, SC_Enter_Battle.Parser);
            Check(enterB is { Ret: 0, BattleUid: > 0, RandomSeed: > 0 }, "SC_Enter_Battle failed");
            var startB = await c.Request(20906, new CS_Start_Battle
            {
                BattleUid = enterB.BattleUid, BattleType = enterB.BattleType, BattleFieldId = enterB.BattleFieldId
            }, 20907, SC_Start_Battle.Parser);
            Check(startB is { Ret: 0 } && startB.BattleUid == enterB.BattleUid, "SC_Start_Battle failed");
            var pauseB = await c.Request(20904, new CS_Pause_Battle
            {
                BattleUid = enterB.BattleUid, BattleType = enterB.BattleType, BattleFieldId = enterB.BattleFieldId,
                Pause = true, TimeStamp = 1798171934
            }, 20905, SC_Pause_Battle.Parser);
            Check(pauseB is { Result: 0, Pause: true } && pauseB.BattleUid == enterB.BattleUid &&
                  pauseB.BattleType == enterB.BattleType && pauseB.BattleFieldId == enterB.BattleFieldId,
                $"SC_Pause_Battle (pause=true) failed: {pauseB}");
            var resumeB = await c.Request(20904, new CS_Pause_Battle
            {
                BattleUid = enterB.BattleUid, BattleType = enterB.BattleType, BattleFieldId = enterB.BattleFieldId,
                Pause = false, TimeStamp = 1798171937
            }, 20905, SC_Pause_Battle.Parser);
            Check(resumeB is { Result: 0, Pause: false } && resumeB.BattleUid == enterB.BattleUid,
                $"SC_Pause_Battle (pause=false) failed: {resumeB}");
            var allBattle = await c.Request(20912, new CS_All_Battle_Data_Req(), 20913, SC_All_Battle_Data_Rsp.Parser);
            Check(allBattle.Result == 0, "SC_All_Battle_Data_Rsp failed");
            var reportB = await c.Request(23800, new CS_Battle_Log_Report
            {
                BattleUid = enterB.BattleUid, SegmentId = 1
            }, 23801, SC_Battle_Log_Report.Parser);
            Check(reportB is { Ret: 0, SegmentId: 1 }, "SC_Battle_Log_Report failed");
            var trialMember0 = tmpTeam13.CurTeam.TeamData.MemberData.Single(m => m.MemberSlotId == 1).InstId;
            SC_Outside_Attrib_Ntf? leaveAttribNtf = null;
            var leaveB = await c.Request(20902, new CS_Leave_Battle
            {
                BattleUid = enterB.BattleUid, BattleType = enterB.BattleType, BattleFieldId = enterB.BattleFieldId,
                BattleResult = EBattleResultType.EnmBattleResultTypeSuccess,
                CharacterData =
                {
                    new CharacterAttribInfo { InstId = trialMember0, CurrentHp = 54108745, PermanentLiquid = 783311 }
                }
            }, 20903, SC_Leave_Battle.Parser, onPush: pkg =>
            {
                if (pkg.Head.Cmd == 20802) leaveAttribNtf = SC_Outside_Attrib_Ntf.Parser.ParseFrom(pkg.Body);
            });
            Check(leaveB is { Ret: 0 } && leaveB.BattleUid == enterB.BattleUid, "SC_Leave_Battle failed");
            Check(leaveAttribNtf != null && leaveAttribNtf.Data.InstId == trialMember0 &&
                  leaveAttribNtf.Data.AttribData.Single(a => a.AttribType == 1001).TotalBase == 54108744 &&
                  leaveAttribNtf.Data.AttribData.Single(a => a.AttribType == 1150).TotalBase == 783311,
                "SC_Leave_Battle did not push SC_Outside_Attrib_Ntf with clamped HP and liquid before 20903");
            var clearB = await c.Request(20910, new CS_Clear_Battle_Data_Req { BattleKeys = { 1 } },
                20911, SC_Clear_Battle_Data_Rsp.Parser);
            Check(clearB.Result == 0, "SC_Clear_Battle_Data_Rsp failed");

            // Check representative system handlers (settings, unlock, guides, language, profile)
            var lang = await c.Request(10035, new CS_Set_Language_Req { Language = ByteString.CopyFromUtf8("zh_CN") },
                10036, SC_Set_Language_Rsp.Parser);
            Check(lang.Result == 0 && lang.Language.ToStringUtf8() == "zh_CN", "Set language failed");
            var settings = await c.Request(21800, new CS_Req_Setting(), 21801, SC_Res_Setting.Parser);
            Check(settings.Result == 0 && settings.Modules.Count == 8, "Settings query failed");
            var unlock = await c.Request(10910, new CS_Unlock_Data_Get(), 10911, SC_Unlock_Data_Get.Parser);
            Check(unlock.Result == 0 && unlock.UnlockFeatureList.Any(f => f.FeatureId == 13), "Unlock query failed");
            var checkDefaultSp = await c.Request(20027, new CS_Req_Check_Teleport { TeleportId = 12020019 },
                20028, SC_Res_Check_Teleport.Parser);
            Check(checkDefaultSp is { Result: 0, TeleportId: 12020019 }, "Default world 100 savepoint check failed");
            var enterDefaultSp = await c.Request(10013, new CS_Enter_Map
                { RoleId = roleId, MapId = 100001001001, SavepointId = 12020019 }, 10014, SC_Enter_Map.Parser);
            var readyDefaultSp = await c.Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(enterDefaultSp is { Result: 0, SavepointId: 12020019 } &&
                  readyDefaultSp is { BornPosType: EnmBornPosType.EnmBornSavePoint, SavepointId: 12020019 },
                "Default world 100 savepoint enter failed");
            Check((await c.Finish(roleId, 100001001001)).Result == 0, "Default world 100 savepoint finish failed");
            var clearedTrials = await c.Read(23303, SC_TmpCharacter_Del_Ntf.Parser);
            Check(clearedTrials.List.Count == 2, "Map transition did not clear the 2 trial characters");
            var world100Tp = resources.Tables.Rows<Pb.Resource.P_FunctionalNPCTable>()
                .First(n => n.Type == 106 &&
                    resources.Tables.TryGet<Pb.Resource.P_MapDataTable>(n.MapID, out var m) &&
                    m.BClientOnly == 0 && m.WorldID == 100 &&
                    n.TemplateID != MapService.DefaultTeleportTemplateId);
            var tpUnlock = await c.Request(20010, new CS_Req_Unlock_Teleport { TeleportId = world100Tp.ID },
                20011, SC_Res_Unlock_Teleport.Parser);
            var tpDup = await c.Request(20010, new CS_Req_Unlock_Teleport { TeleportId = world100Tp.ID },
                20011, SC_Res_Unlock_Teleport.Parser);
            Check(tpUnlock.Result == 0 && tpDup.Result == (uint)EnmTextCode.EnmTextTeleportAlreadyUnlock,
                $"Teleport unlock/duplicate failed: {tpUnlock.Result}/{tpDup.Result}");
            var enterTp = await c.Request(10013, new CS_Enter_Map
                { RoleId = roleId, MapId = 100001001001, TeleportId = world100Tp.ID }, 10014, SC_Enter_Map.Parser);
            var readyTp = await c.Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(enterTp is { Result: 0 } && enterTp.TeleportId == world100Tp.ID &&
                  readyTp.BornPosType == EnmBornPosType.EnmBornTeleport && readyTp.TeleportId == world100Tp.ID,
                "Teleport enter failed");
            Check((await c.Finish(roleId, 100001001001)).Result == 0, "Teleport finish failed");
            var trigger = await c.Request(10900, new CS_Progress_Event_Trigger
                { Event = 161, Args = { ByteString.CopyFromUtf8("1002") } },
                10901, SC_Progress_Event_Trigger.Parser);
            var unlockNtf = await c.Read(10913, SC_Unlock_Feature_Update_Ntf.Parser);
            Check(trigger.Result == 0 &&
                  unlockNtf.UnlockFeatureList.Any(f => f.FeatureId == 72),
                "Progress event 161:1002 did not unlock feature 72");
            var unlockAfter = await c.Request(10910, new CS_Unlock_Data_Get(), 10911, SC_Unlock_Data_Get.Parser);
            Check(unlockAfter.Result == 0 && unlockAfter.UnlockFeatureList.Any(f => f.FeatureId == 72),
                "Feature 72 did not persist in SC_Unlock_Data_Get");
            var profile = await c.Request(23900, new CS_Profile_Full_Data_Req(), 23901, SC_Profile_Full_Data_Rsp.Parser);
            Check(profile.Result == 0 && profile.ProfileData.Uid == roleId &&
                  profile.ProfileData.HeadIconId == 22210012 &&
                  profile.UnlockedHeadIconList.Contains(22210012),
                $"Profile query failed or missing male head icon: {profile}");

            // 3. Dungeon quest tracking (WorldType=2, WorldID=212 must not fail with 1501).
            var trackDungeon = await c.Request(10322, new CS_Task_Track_Req
            {
                WorldMapId = 212, Task = new TaskIdType { TaskType = 1, TaskId = 10001 }
            }, 10323, SC_Task_Track_Rsp.Parser);
            Check(trackDungeon is { Result: 0, WorldMapId: 212 },
                $"Dungeon WorldID=212 track failed: {trackDungeon.Result}");

            // 4. Open-world collection operate, duplicate rejection, persistence & lockpicking unlock.
            var parityAwards = new List<SC_Award_Show_Ntf>();
            var parityCollections = new List<SC_Collection_Data_Ntf>();
            void DrainParityPush(CSMsgPkg pkg)
            {
                if (pkg.Head.Cmd == 10217) parityAwards.Add(SC_Award_Show_Ntf.Parser.ParseFrom(pkg.Body));
                else if (pkg.Head.Cmd == 20104) parityCollections.Add(SC_Collection_Data_Ntf.Parser.ParseFrom(pkg.Body));
            }
            var col1 = await c.Request(20102, new CS_Collection_Operate
                { UniqId = 411005, Op = ENU_COLLECTION_OP.EnCollectionOpCollect },
                20103, SC_Collection_Operate.Parser, onPush: DrainParityPush);
            var col2 = await c.Request(20102, new CS_Collection_Operate
                { UniqId = 200423001, Op = ENU_COLLECTION_OP.EnCollectionOpCollect },
                20103, SC_Collection_Operate.Parser, onPush: DrainParityPush);
            var colDup = await c.Request(20102, new CS_Collection_Operate
                { UniqId = 411005, Op = ENU_COLLECTION_OP.EnCollectionOpCollect },
                20103, SC_Collection_Operate.Parser, onPush: DrainParityPush);
            Check(col1 is { Result: 0 } && col1.CollectionItem.Status == EnmCollectionStatus.EcsDestroyed &&
                  col2 is { Result: 0 } && col2.CollectionItem.Status == EnmCollectionStatus.EcsDestroyed &&
                  colDup.Result == 1052,
                $"Collection operate/duplicate failed: {col1.Result}/{col2.Result}/{colDup.Result}");
            var bagAfterCol = await c.Request(10210, new CS_Item_Bag_Get_List(), 10211, SC_Item_Bag_Get_List.Parser,
                onPush: DrainParityPush);
            Check(bagAfterCol.Items.Any(i => i.ItemId == 21800001 && i.ItemNum >= 1) &&
                  bagAfterCol.Items.Any(i => i.ItemId == 21206044 && i.ItemNum >= 1),
                "Collection drops 21800001 / 21206044 were not granted");
            Check(parityAwards.Any(a => a.Source == EnmItemReason.EnmItemChangeCollect &&
                                        a.Items.Any(i => i.ItemId == 21800001)),
                "Collection operate did not push SC_Award_Show_Ntf (10217)");
            var colList = await c.Request(20100, new CS_Collection_Get_List { BlockList = { 100001002004 } },
                20101, SC_Collection_Get_List.Parser, onPush: DrainParityPush);
            Check(colList.Result == 0 &&
                  colList.ItemList.Any(x => x.UniqId == 411005 &&
                                            x.Status is EnmCollectionStatus.EcsCollected or EnmCollectionStatus.EcsDestroyed),
                "Collected static object 411005 missing from SC_Collection_Get_List");
            parityCollections.Clear();
            var lockPick = await c.Request(23962, new CS_LockPicking_Action_Req
                { LockInstanceId = 30010, IsSuccess = true }, 23963, SC_LockPicking_Action_Rsp.Parser,
                onPush: DrainParityPush);
            var chest111059 = await c.Request(20102, new CS_Collection_Operate
                { UniqId = 111059, Op = ENU_COLLECTION_OP.EnCollectionOpCollect },
                20103, SC_Collection_Operate.Parser, onPush: DrainParityPush);
            Check(lockPick is { Result: 0, IsSuccess: true } &&
                  parityCollections.Any(u => u.NtfList.Any(x => x.UniqId == 111059 &&
                                                                x.Status == EnmCollectionStatus.EcsCanCollect)),
                "Lockpicking 30010 did not push SC_Collection_Data_Ntf unlocking chest 111059");
            Check(chest111059 is { Result: 0 } &&
                  chest111059.CollectionItem.Status == EnmCollectionStatus.EcsDestroyed,
                $"Unlocked chest 111059 operate failed: {chest111059.Result}");

            // 5. Configurable official starter mails & full mail flow.
            var configuredMails = new MailOptions().LoadResolvedMails(AppContext.BaseDirectory)
                .Where(static m => m.Id != 0).OrderBy(static m => m.Id).ToList();
            var expectedMailIds = configuredMails.Select(static m => m.Id).ToArray();
            var expectedClaimIds = configuredMails
                .Where(static m => m.Items.Any(static i => i.ItemId != 0 && i.Count != 0))
                .Select(static m => m.Id).ToArray();
            var expectedImportantIds = configuredMails.Where(static m => m.Important).Select(static m => m.Id).ToArray();
            var mailInit = await c.Request(20600, new CS_Mail_Get_List { FromMailId = 0, Count = -1 },
                20601, SC_Mail_Get_List.Parser, onPush: DrainParityPush);
            Check(mailInit.Mails.Select(m => m.MailId).SequenceEqual(expectedMailIds),
                $"Expected configured starter mails [{string.Join(',', expectedMailIds)}], got [{string.Join(',', mailInit.Mails.Select(m => m.MailId))}]");
            var mailOld = await c.Request(20600, new CS_Mail_Get_List { FromMailId = 1, Count = 20 },
                20601, SC_Mail_Get_List.Parser, onPush: DrainParityPush);
            Check(mailOld.Mails.Count == 0, "Old mail pagination before ID 1 should be empty");
            var mailRead = await c.Request(20602, new CS_Mail_Read { MailId = 3 }, 20603, SC_Mail_Read.Parser,
                onPush: DrainParityPush);
            Check(mailRead is { Result: 0, MailId: 3 }, "CS_Mail_Read failed");
            parityAwards.Clear();
            var mailClaimAll = await c.Request(20610, new CS_Mail_Recv_All_Attachments(),
                20611, SC_Mail_Recv_All_Attachments.Parser, onPush: DrainParityPush);
            var charsAfterMail = await c.Request(10101, new CS_Character_List_Req(), 10102, SC_Character_List_Rsp.Parser,
                onPush: DrainParityPush);
            Check(mailClaimAll.Result == 0 &&
                  mailClaimAll.MailIds.SequenceEqual(expectedClaimIds) &&
                  parityAwards.Any(a => a.Source == EnmItemReason.EnmItemChangeMail &&
                                        a.Items.Any(i => i.ItemId == 11051011)),
                "CS_Mail_Recv_All_Attachments failed to claim all configured mails or push award show");
            Check(!expectedMailIds.Contains(7u) || charsAfterMail.List.Any(ch => ch.CharacterId == 1011),
                "Claiming starter mail 7 did not unlock character 1011");
            var mailDelRead = await c.Request(20608, new CS_Mail_Del_All_Readed(),
                20609, SC_Mail_Del_All_Readed.Parser, onPush: DrainParityPush);
            Check(mailDelRead.Result == 0, "CS_Mail_Del_All_Readed failed");
            var mailAfterDel = await c.Request(20600, new CS_Mail_Get_List { FromMailId = 0, Count = -1 },
                20601, SC_Mail_Get_List.Parser, onPush: DrainParityPush);
            Check(mailAfterDel.Mails.Select(m => m.MailId).SequenceEqual(expectedImportantIds),
                $"Expected only important mails [{string.Join(',', expectedImportantIds)}] after delete readed (and no re-seed), got [{string.Join(',', mailAfterDel.Mails.Select(m => m.MailId))}]");

            // 6. Activities, Sign-In, Task Activity, Sign Gift & Abyss.
            var actList = await c.Request(21700, new CS_Activity_List_Req(), 21701, SC_Activity_List_Res.Parser,
                onPush: DrainParityPush);
            var actIds = actList.ActivityList.ActivityInfos.Select(a => a.ActivityId).ToHashSet();
            Check(actList.Result == 0 && actIds.Contains(1001) && actIds.Contains(1019) &&
                  actIds.Contains(1002) && actIds.Contains(1003),
                $"Activity list missing expected active IDs: [{string.Join(',', actIds)}]");
            Check(actList.ActivityList.ActivityInfos.All(a => a.RecommendTask != null && a.EarlyRequiredTask != null),
                "ActivityInfo must always serialize non-null RecommendTask and EarlyRequiredTask (LuaProtobuf nil crash guard)");
            var dailyMission = await c.Request(21150, new CS_Daily_Mission_Query(), 21151, SC_Daily_Mission_Query.Parser,
                onPush: DrainParityPush);
            Check(dailyMission.Result == 0 && dailyMission.Data?.MissionListData != null && dailyMission.Data.RewardData != null,
                "SC_Daily_Mission_Query missing nested non-null Data/MissionListData/RewardData");
            var blindbox = await c.Request(24480, new CS_BlindboxActivity_Data_Req { ActivityId = 1020 },
                24481, SC_BlindboxActivity_Data_Rsp.Parser, onPush: DrainParityPush);
            Check(blindbox.Info != null && blindbox.Info.ActivityId == 1020,
                "SC_BlindboxActivity_Data_Rsp missing Info submessage");
            var challengeStage = await c.Request(23950, new CS_ChallengeStage_Data_Req { ActivityId = 1001 },
                23951, SC_ChallengeStage_Data_Rsp.Parser, onPush: DrainParityPush);
            Check(challengeStage.Result == 0, "CS_ChallengeStage_Data_Req failed");
            var signData = await c.Request(20751, new CS_SignIn_Activity_Data { ActivityId = 1001 },
                20752, SC_SignIn_Activity_Data.Parser, onPush: DrainParityPush);
            Check(signData.Result == 0 && signData.ActivityData.SigninDatas.Count >= 14 &&
                  signData.ActivityData.SigninDatas[0].IsSignedIn,
                "Sign-in activity 1001 data invalid");
            var signClaim = await c.Request(20753, new CS_SignIn_Activity_Reward { ActivityId = 1001 },
                20754, SC_SignIn_Activity_Reward.Parser, onPush: DrainParityPush);
            Check(signClaim is { Result: 0, ActivityId: 1001, Day: >= 1 } && signClaim.RewardItems.Count > 0,
                $"Sign-in activity 1001 claim failed: {signClaim}");
            var taskAct = await c.Request(23200, new CS_Task_Activity_Data_Req { ActivityId = 1002 },
                23201, SC_Task_Activity_Data_Rsp.Parser, onPush: DrainParityPush);
            Check(taskAct is { Result: 0, ActivityId: 1002 } && taskAct.ActivityData.Count > 0,
                "Task activity 1002 data invalid");
            var signGift = await c.Request(20850, new CS_Sign_Gift_List_Req(), 20851, SC_Sign_Gift_List_Rsp.Parser,
                onPush: DrainParityPush);
            Check(signGift.Result == 0 && signGift.Gifts.Any(g => g.GiftId == 1001),
                "Sign gift list missing gift 1001");
            var abyss = await c.Request(22100, new CS_Req_Abyss_Info(), 22101, SC_Res_Abyss_Info.Parser,
                onPush: DrainParityPush);
            Check(abyss.Result == 0 && abyss.AbyssData != null &&
                  abyss.ActiveAbyssList.Any(a => a.AbyssId == 1000) &&
                  abyss.ActiveAbyssList.Any(a => a.AbyssId == 2000),
                "Abyss info invalid or missing 1000/2000");
            var abyssEnter = await c.Request(22102, new CS_Req_Abyss_Enter { AbyssId = 1000, Layer = 1, Room = 1 },
                22103, SC_Res_Abyss_Enter.Parser, onPush: DrainParityPush);
            var abyssFinish = await c.Request(22104, new CS_Req_Abyss_Finish
                { AbyssId = 1000, IsWin = true, TaskFinish = { 1, 2 } }, 22105, SC_Res_Abyss_Finish.Parser,
                onPush: DrainParityPush);
            Check(abyssEnter.Result == 0 && abyssFinish is { Result: 0, CurStar: 2, AbyssStar: 2 },
                "Abyss enter/finish flow failed");

            // 7. Activity & Gacha Schedule persistence + full 10-pull/pity/conversion checks.
            var tmpDir = Path.Combine(Path.GetTempPath(), $"sp_sched_check_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpDir);
            try
            {
                var actPath = Path.Combine(tmpDir, "activity-schedule.json");
                var actSvc = new ActivityScheduleService(resources.Tables, TimeProvider.System, actPath);
                var actSnap = actSvc.Snapshot();
                Check(actSnap.Activities.Count >= 22, $"Expected >=22 activity/abyss entries, got {actSnap.Activities.Count}");
                var nowU = actSnap.Now;
                // Toggle 1019 off -> stays closed and persists across reload; keep saved timestamps.
                var (afterOff, _) = actSvc.Save(new ScheduleEditRequest(actSnap.Revision,
                    [new ScheduleChange(1019, false, 0, 0)]));
                var actSvcReload = new ActivityScheduleService(resources.Tables, TimeProvider.System, actPath);
                Check(!actSvcReload.IsActive(1019) &&
                      actSvcReload.Snapshot().Revision == afterOff.Revision &&
                      actSvcReload.Snapshot().Activities.Single(a => a.Id == 1019).StartTime > 0,
                    "Activity 1019 disabled state or default timestamps did not persist");
                // Future window -> not active yet.
                var (afterFuture, _) = actSvcReload.Save(new ScheduleEditRequest(afterOff.Revision,
                    [new ScheduleChange(1019, true, nowU + 3600, nowU + 7200)]));
                Check(!actSvcReload.IsActive(1019), "Future activity 1019 should not be active");
                // Reset -> back to default active Phase 1 window.
                var (afterReset, _) = actSvcReload.Save(new ScheduleEditRequest(afterFuture.Revision,
                    [new ScheduleChange(1019, false, 0, 0, Reset: true)]));
                Check(actSvcReload.IsActive(1019) && !afterReset.Activities.Single(a => a.Id == 1019).Custom,
                    "Activity 1019 reset did not restore default active window");

                // Optimistic revision conflict must throw ScheduleConflictException.
                var threwConflict = false;
                try
                {
                    actSvcReload.Save(new ScheduleEditRequest(afterFuture.Revision,
                        [new ScheduleChange(1019, false, 0, 0)]));
                }
                catch (ScheduleConflictException) { threwConflict = true; }
                Check(threwConflict, "Stale revision did not throw ScheduleConflictException");

                // Gacha schedule persistence + default Phase 1 vs Phase 2 windows.
                var gachaPath = Path.Combine(tmpDir, "gacha-schedule.json");
                var gachaSvc = new GachaScheduleService(resources.Tables, TimeProvider.System, gachaPath);
                var gSnap = gachaSvc.Snapshot();
                Check(gSnap.Pools.Count == 7, $"Expected 7 gacha pools, got {gSnap.Pools.Count}");
                Check(gachaSvc.TryGetActiveWindow(1001, gSnap.Now, out _) &&
                      gachaSvc.TryGetActiveWindow(2001, gSnap.Now, out _) &&
                      gachaSvc.TryGetActiveWindow(3001, gSnap.Now, out _) &&
                      !gachaSvc.TryGetActiveWindow(2002, gSnap.Now, out _) &&
                      !gachaSvc.TryGetActiveWindow(3002, gSnap.Now, out _),
                    "Unexpected default gacha pool availability");
                var (gAfter, _) = gachaSvc.Save(new ScheduleEditRequest(gSnap.Revision,
                    [new ScheduleChange(2002, true, nowU - 60, nowU + 3600)]));
                var gReload = new GachaScheduleService(resources.Tables, TimeProvider.System, gachaPath);
                Check(gReload.TryGetActiveWindow(2002, gReload.Now, out _) &&
                      gReload.Snapshot().Revision == gAfter.Revision,
                    "Gacha pool 2002 enable did not persist");
            }
            finally
            {
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }

            // Test real 10-pull, pity, and duplicate conversion over TCP after unlocking GuideDrawn.
            var (gView, gState) = store.LoadGameplay(checked((long)roleId));
            gState!.Characters.GuideDrawn = true;
            store.SaveGameplay(gView, gState, new Dictionary<uint, long> { [21100001] = 20, [21100002] = 20 }, null);

            var poolsOpen = await c.Request(10722, new CS_Get_Pool_Info(), 10723, SC_Get_Pool_Info.Parser,
                onPush: DrainParityPush);
            Check(poolsOpen.Result == 0 &&
                  poolsOpen.PoolInfo.Any(p => p.PoolId == 1001) &&
                  poolsOpen.PoolInfo.Any(p => p.PoolId == 2001) &&
                  poolsOpen.PoolInfo.Any(p => p.PoolId == 3001) &&
                  poolsOpen.PoolInfo.Any(p => p.PoolId == 4001) &&
                  !poolsOpen.PoolInfo.Any(p => p.PoolId == 2002),
                "Active pool list mismatch after guide");

            var closedDraw = await c.Request(10720, new CS_Do_Gacha { PoolId = 2002, IsMult = false },
                10721, SC_Do_Gacha_Result.Parser, onPush: DrainParityPush);
            Check(closedDraw.Result == (int)EnmTextCode.EnmTextGachaTimeErr,
                $"Drawing closed pool 2002 should return 2403, got {closedDraw.Result}");

            SC_Precious_Award_Show_Ntf? gachaAward = null;
            void DrainGachaPush(CSMsgPkg pkg)
            {
                DrainParityPush(pkg);
                if (pkg.Head.Cmd == 10206) gachaAward = SC_Precious_Award_Show_Ntf.Parser.ParseFrom(pkg.Body);
            }
            var multiDraw = await c.Request(10720, new CS_Do_Gacha { PoolId = 2001, IsMult = true },
                10721, SC_Do_Gacha_Result.Parser, onPush: DrainGachaPush);
            var poolsAfterDraw = await c.Request(10722, new CS_Get_Pool_Info { PoolId = { 2001 } },
                10723, SC_Get_Pool_Info.Parser, onPush: DrainGachaPush);
            Check(multiDraw.Result == 0 &&
                  multiDraw.Cost.Single() is { ItemId: 21100002, Count: 10 } &&
                  multiDraw.PoolInfo.Single().AccumulateDrawCount == 10 &&
                  poolsAfterDraw.PoolInfo.Single().AccumulateDrawCount == 10 &&
                  gachaAward != null &&
                  gachaAward.Source == EnmItemReason.EnmItemChangeGachaReward &&
                  gachaAward.Items.Count == 10,
                "10-pull on limited pool 2001 failed or did not push 10-item SC_Precious_Award_Show_Ntf");

            var afterDrawState = store.LoadGameplay(checked((long)roleId)).State!;
            Check(afterDrawState.Gacha.FirstMultiDone &&
                  afterDrawState.Gacha.Pools[2001].AccumulateDrawCount == 10,
                "Gacha state was not persisted after 10-pull");

            var p2001Open = poolsOpen.PoolInfo.Single(p => p.PoolId == 2001);
            Check(p2001Open.SsrTriggerLeftDraw == 100 && p2001Open.SsrupTriggerLeftDraw == 100,
                $"Limited pool 2001 should start at 100/100 pity, got {p2001Open.SsrTriggerLeftDraw}/{p2001Open.SsrupTriggerLeftDraw}");

            // Batch rebate claim: find a pool with >=2 rebate tiers and verify cumulative claiming + TakeRebateMaxDraws.
            if (resources.Tables.TryGet("C_GachaTable", out var cGachaTbl) &&
                resources.Tables.TryGet("C_GachaRebateTable", out var cRebateTbl))
            {
                var poolRow = cGachaTbl.Rows.FirstOrDefault(r =>
                {
                    var pid = r.TryGet<uint>("ID", out var x) ? x : 0u;
                    var gid = r.TryGet<uint>("RebateGroupId", out var g) ? g : 0u;
                    return gid != 0 && poolsOpen.PoolInfo.Any(p => p.PoolId == pid) &&
                        cRebateTbl.Rows.Count(rr => rr.TryGet<uint>("GroupId", out var rg) && rg == gid) >= 2;
                });
                if (poolRow != null)
                {
                    var rebatePoolId = poolRow.TryGet<uint>("ID", out var rp) ? rp : 0u;
                    var rebateGroupId = poolRow.TryGet<uint>("RebateGroupId", out var rgId) ? rgId : 0u;
                    var triggers = cRebateTbl.Rows
                        .Where(rr => rr.TryGet<uint>("GroupId", out var rg) && rg == rebateGroupId &&
                                     rr.TryGet<uint>("CountTrigger", out var tr) && tr > 0)
                        .Select(rr => rr.TryGet<uint>("CountTrigger", out var tr) ? tr : 0u)
                        .Order()
                        .Take(2)
                        .ToList();
                    var maxTrig = triggers[^1];
                    var (rebateView, rebateDraft) = store.LoadGameplay(checked((long)roleId));
                    rebateDraft!.Gacha.Pools[rebatePoolId] = new SavedGachaPoolState { AccumulateDrawCount = maxTrig };
                    store.SaveGameplay(rebateView, rebateDraft, new Dictionary<uint, long>(), null);

                    var rebateClaimRsp = await c.Request(10724,
                        new CS_Gacha_Rebate_Claim_Req { PoolId = rebatePoolId, CountTrigger = maxTrig },
                        10725, SC_Gacha_Rebate_Claim_Rsp.Parser, onPush: DrainParityPush);
                    var poolAfterRebate = await c.Request(10722, new CS_Get_Pool_Info { PoolId = { rebatePoolId } },
                        10723, SC_Get_Pool_Info.Parser, onPush: DrainParityPush);
                    var rebateState = store.LoadGameplay(checked((long)roleId)).State!.Gacha.Pools[rebatePoolId];
                    Check(rebateClaimRsp.Result == 0 &&
                          triggers.All(t => rebateState.ClaimedRebates.Contains(t)) &&
                          poolAfterRebate.PoolInfo.Single().TakeRebateMaxDraws == maxTrig,
                        $"Batch rebate claim on pool {rebatePoolId} up to {maxTrig} failed");
                }
            }

            // Newbie pool 4001: 5x 10-draws (50/50) returns Ret=0 on 50th draw, rejects 6th, omits unfiltered, Ret=2 when filtered.
            var (nbView, nbState) = store.LoadGameplay(checked((long)roleId));
            store.SaveGameplay(nbView, nbState!, new Dictionary<uint, long> { [21100001] = 48 }, null);
            for (var n = 1; n <= 5; n++)
            {
                var nbDraw = await c.Request(10720, new CS_Do_Gacha { PoolId = 4001, IsMult = true },
                    10721, SC_Do_Gacha_Result.Parser, onPush: DrainParityPush);
                Check(nbDraw.Result == 0 &&
                      nbDraw.PoolInfo.Single() is { PoolId: 4001, Ret: 0 } p4001 &&
                      p4001.AccumulateDrawCount == (uint)(n * 10),
                    $"Newbie pool 4001 draw {n} expected Ret=0 and count {n * 10}, got {nbDraw}");
            }
            var nbExtra = await c.Request(10720, new CS_Do_Gacha { PoolId = 4001, IsMult = true },
                10721, SC_Do_Gacha_Result.Parser, onPush: DrainParityPush);
            var poolsNo4001 = await c.Request(10722, new CS_Get_Pool_Info(), 10723, SC_Get_Pool_Info.Parser,
                onPush: DrainParityPush);
            var filtered4001 = await c.Request(10722, new CS_Get_Pool_Info { PoolId = { 4001 } },
                10723, SC_Get_Pool_Info.Parser, onPush: DrainParityPush);
            Check(nbExtra.Result == (int)EnmTextCode.EnmTextGachaNewbieClosed &&
                  poolsNo4001.PoolInfo.All(p => p.PoolId != 4001) &&
                  filtered4001.PoolInfo.Single() is { PoolId: 4001, Ret: 2 },
                "Newbie pool 4001 exhaustion behavior mismatch");

            // 8. Sub-region fog unlock, teleport anchors (思维图钉), exploration rewards & cluster unlock.
            var regionProg = await c.Request(21200, new CS_Req_Region_Progress(), 21201, SC_Res_Region_Progress.Parser);
            Check(regionProg.Result == 0 &&
                  regionProg.RegionProgress.Select(r => r.RegionId).Order().SequenceEqual([100001001u, 100001002u, 100001004u]) &&
                  regionProg.RegionProgress.Single(r => r.RegionId == 100001001u).SubRegionProgress
                      .Any(sr => sr.SubRegionId == 100001001002),
                $"SC_Res_Region_Progress missing expected regions or unlocked 100001001002: {regionProg}");

            c.SubRegionUnlocks.Clear();
            c.SubRegionUpdates.Clear();
            if (world100Tp.ID != 11112401)
            {
                var tp1111 = await c.Request(20010, new CS_Req_Unlock_Teleport { TeleportId = 11112401 },
                    20011, SC_Res_Unlock_Teleport.Parser);
                Check(tp1111 is { Result: 0, TeleportId: 11112401 }, $"Teleport 11112401 unlock failed: {tp1111.Result}");
            }
            var regionAfterTp = await c.Request(21200, new CS_Req_Region_Progress(), 21201, SC_Res_Region_Progress.Parser);
            var sr1001 = regionAfterTp.RegionProgress.Single(r => r.RegionId == 100001001u).SubRegionProgress
                .Single(sr => sr.SubRegionId == 100001001001);
            Check(sr1001.CurProgress == 223 && sr1001.SecurityLevel == 1,
                $"Sub-region 100001001001 after unlocking 11112401 expected cur_progress=223/security=1, got {sr1001.CurProgress}/{sr1001.SecurityLevel}");
            if (world100Tp.ID != 11112401)
            {
                Check(c.SubRegionUnlocks.Any(u => u.SubRegionId == 100001001001) &&
                      c.SubRegionUpdates.Any(u => u.RegionId == 100001001u &&
                                                  u.SubRegionData.SubRegionId == 100001001001 &&
                                                  u.SubRegionData.CurProgress == 223),
                    "Unlocking 11112401 did not push 21204/21205 with cur_progress=223");
            }

            var clusterLeave = await c.Request(20902, new CS_Leave_Battle
            {
                BattleType = EBattleType.EnmBattleTypePatrol,
                BattleInstId = 11130308,
                BattleResult = EBattleResultType.EnmBattleResultTypeSuccess
            }, 20903, SC_Leave_Battle.Parser);
            var tpNtf = await c.Read(20016, SC_Unlock_Teleport_Ntf.Parser);
            var srUnlock = await c.Read(21204, SC_Unlock_Sub_Region_Ntf.Parser);
            var srUpdate = await c.Read(21205, SC_Sub_Region_Update_Ntf.Parser);
            Check(clusterLeave.Ret == 0 &&
                  tpNtf.TeleportIdList.Contains(11132401) &&
                  srUnlock.SubRegionId == 100001001003 &&
                  srUpdate.SubRegionData.SubRegionId == 100001001003,
                "Defeating cluster 11130308 did not push SC_Unlock_Teleport_Ntf (20016) for 11132401 and unlock 100001001003");

            // Seed finished POIs in 100001001001 to reach >=20% exploration and verify reward claim + duplicate rejection.
            var (rView, rState) = store.LoadGameplay(checked((long)roleId));
            var morgueProg = resources.Tables.Get<Pb.Resource.P_RegionProgressTable_Morgue>(100001001001);
            var morgueSeqs = resources.Tables.Rows<Pb.Resource.P_RegionSequenceTable_Morgue>()
                .ToDictionary(s => s.ID);
            var regTypes = resources.Tables.Rows<Pb.Resource.P_RegionProgressTypeRegistTable>()
                .ToDictionary(t => t.ID);
            foreach (var seqId in morgueProg.SequenceID)
            {
                if (!morgueSeqs.TryGetValue(seqId, out var seq) ||
                    !regTypes.TryGetValue(seq.Type, out var rt) || rt.IsTask == 0) continue;
                foreach (var poiId in seq.ParamID)
                    rState!.Quests.Finished.Add(new(2, checked((uint)poiId)));
            }
            store.SaveGameplay(rView, rState!, new Dictionary<uint, long>(), null);

            SC_Sub_Region_Update_Ntf? claimUpdateBeforeRsp = null;
            var claimRsp = await c.Request(21202, new CS_Req_Claim_Reward { SubRegionId = 100001001001 },
                21203, SC_Res_Claim_Reward.Parser, onPush: pkg =>
                {
                    if (pkg.Head.Cmd == 21205) claimUpdateBeforeRsp = SC_Sub_Region_Update_Ntf.Parser.ParseFrom(pkg.Body);
                });
            Check(claimRsp is { Result: 0, SubRegionId: 100001001001 } &&
                  claimRsp.ProgressValues.Contains(20u) &&
                  claimUpdateBeforeRsp != null &&
                  claimUpdateBeforeRsp.SubRegionData.ClaimedProgressValue.Contains(20u),
                $"Region reward claim failed or missing pre-response 21205: {claimRsp}");
            var dupClaimRsp = await c.Request(21202, new CS_Req_Claim_Reward { SubRegionId = 100001001001 },
                21203, SC_Res_Claim_Reward.Parser, onPush: DrainParityPush);
            Check(dupClaimRsp.Result == (uint)EnmTextCode.EnmTextSubRegionNoAvailableRewards,
                $"Duplicate region reward claim expected 3300, got {dupClaimRsp.Result}");

            // 9. 《档案》 (207001001001) auto map trial team (1012 / [100140]) & monster 42001 parity.
            await c.Enter(roleId, 207001001001);
            var archiveFin = await c.Finish(roleId, 207001001001);
            var archiveTrialAdd = await c.Read(23302, SC_TmpCharacter_Add_Ntf.Parser);
            Check(archiveFin.Result == 0 &&
                  archiveTrialAdd.List.Any(ch => ch.TmpCharacterId == 100140),
                "Entering 207001001001 did not auto-push SC_TmpCharacter_Add_Ntf (23302) for 100140");
            var archiveTrials = await c.Request(23300, new CS_TmpCharacter_List_Req(),
                23301, SC_TmpCharacter_List_Rsp.Parser);
            var trial100140 = archiveTrials.List.Single();
            Check(trial100140.TmpCharacterId == 100140 &&
                  trial100140.AttribData.Any(a => a is { AttribType: 101, TotalBase: 43524744, TotalAdd: 10584000 }) &&
                  trial100140.AttribData.Any(a => a is { AttribType: 102, TotalBase: 5082323, TotalMulti: 4500, TotalAdd: 2334500 }) &&
                  trial100140.AttribData.Any(a => a is { AttribType: 1001, TotalBase: 54108744 }),
                "Trial protagonist 100140 attributes mismatch");
            var archiveTeam = await c.Request(10120, new CS_Character_Teams(), 10121, SC_Character_Teams.Parser);
            Check(archiveTeam.CurTeam.TeamType == (int)EnmTmpTeamType.Map &&
                  archiveTeam.CurTeam.TeamSrc.Src == 207001001001 &&
                  archiveTeam.CurTeam.TeamData.TeamId == 1012 &&
                  archiveTeam.CurTeam.TeamData.MemberData.Single().CharacterId == 1002,
                $"207001001001 CurTeam expected Map/1012 solo male protagonist 1002, got {archiveTeam.CurTeam}");
            var bDataArchive = await c.Request(20908, new CS_Get_Battle_Data_Req
            {
                BattleKey = 2,
                PlayData = new PBBattlePlayData { Type = 4, Id = 9100301801, AttrIds = { 42001 } }
            }, 20909, SC_Get_Battle_Data_Rsp.Parser);
            var dec42001 = BattleDataCipher.Decrypt(roleId, GameHandlers.ServerWorldId, 42001,
                bDataArchive.Data.Single().Data.Span);
            var expected42001 = BattleDataCipher.EncodeRow(
            [
                (1, 42001001), (2, 42001), (3, 101), (4, 279), (5, 33), (6, 200), (7, 10000),
                (8, 20), (9, 1350), (27, 999999999), (28, 5), (29, 2000), (31, 6), (32, 5),
                (33, 2000), (35, 1), (36, 1000), (40, -20000), (41, 2)
            ]);
            Check(dec42001.SequenceEqual(expected42001), "Monster 42001 battle data did not match official #1395");
            await c.Enter(roleId, 100001001001);
            await c.Finish(roleId, 100001001001);
            var archiveTrialDel = await c.Read(23303, SC_TmpCharacter_Del_Ntf.Parser);
            Check(archiveTrialDel.List.Contains(trial100140.InstId),
                "Leaving 207001001001 back to 100001001001 did not push 23303 deleting trial 100140");
            var restoredTeam = await c.Request(10120, new CS_Character_Teams(), 10121, SC_Character_Teams.Parser);
            Check(restoredTeam.CurTeam.TeamType == 0,
                $"Normal team was not restored after leaving 207001001001: {restoredTeam.CurTeam.TeamType}");

            // 9. Functional NPC & map interactable positions (CS_NPC_POS_REQ 24460 + CS_NPC_POS_BY_ID_REQ 24462).
            var npcPosMap = await c.Request(24460, new CS_Npc_Pos_Req { MapIds = { 100001001001 } },
                24461, SC_Npc_Pos_Res.Parser, onPush: DrainParityPush);
            Check(npcPosMap.Result == 0 && npcPosMap.Npcs.Count >= 100,
                $"Expected >=100 functional NPC positions on map 100001001001, got {npcPosMap.Npcs.Count}");
            var cafePos = npcPosMap.Npcs.FirstOrDefault(n => n.Id == 17010100);
            var boardPos = npcPosMap.Npcs.FirstOrDefault(n => n.Id == 281304001);
            Check(cafePos?.Pos is { X: 13983752, Y: 3287555, Z: 3214152 } &&
                  cafePos.Rot is { X: 0, Y: 18000, Z: 0 },
                $"Missing/mismatched cafe barista 17010100 in SC_Npc_Pos_Res: {cafePos}");
            Check(boardPos?.Pos is { X: 13322352, Y: 3228187, Z: 3306839 },
                $"Missing/mismatched clue board 281304001 in SC_Npc_Pos_Res: {boardPos}");

            var comTypes = resources.Tables.Rows<Pb.Resource.P_FunctionalNPC_Com>()
                .Where(r => r.MapID == 100001001001)
                .ToDictionary(r => r.ID, r => r.Type);
            Check(npcPosMap.Npcs.Any(n => comTypes.GetValueOrDefault(n.Id) == 105) &&
                  npcPosMap.Npcs.Any(n => comTypes.GetValueOrDefault(n.Id) == 108),
                "SC_Npc_Pos_Res for map 100001001001 is missing Billboard (105) or Observeboard (108) interactables");

            var npcPosById = await c.Request(24462, new CS_Npc_Pos_By_Id_Req { NpcIds = { 17010100, 281304001 } },
                24463, SC_Npc_Pos_By_Id_Res.Parser, onPush: DrainParityPush);
            Check(npcPosById.Result == 0 &&
                  npcPosById.Npcs.Count == 2 &&
                  npcPosById.Npcs.Any(n => n.Id == 17010100 && n.Pos is { X: 13983752, Y: 3287555, Z: 3214152 }) &&
                  npcPosById.Npcs.Any(n => n.Id == 281304001 && n.Pos is { X: 13322352, Y: 3228187, Z: 3306839 }),
                $"SC_Npc_Pos_By_Id_Res mismatch: {npcPosById}");

            // 10. Batch 1/2/3 parity: FeatureUnlock SubType=58, Newbie, RegionProgress, Patrol positions, Letters, Affinity invite, House, Equipment, Vehicle, Balatro, HorseRace, Coffee, Wanted, Profile
            var testUnlockState = new GameplayState { UnlockedFeatures = [3u, 32u] };
            var testConditions = new FeatureUnlockService(resources.Tables).EvaluateConditions(testUnlockState);
            Check(testConditions.Contains(415004101u) && testConditions.Contains(415009102u),
                $"FeatureUnlockService SubType=58 missing expected dungeon unlock conditions (415004101/415009102)");

            var regionRsp = await c.Request(21200, new CS_Req_Region_Progress(), 21201, SC_Res_Region_Progress.Parser,
                onPush: DrainParityPush);
            Check(regionRsp.Result == 0 && regionRsp.RegionProgress.Sum(r => r.SubRegionProgress.Count) > 0,
                $"CS_Req_Region_Progress failed or empty: {regionRsp.Result}, regions={regionRsp.RegionProgress.Count}");

            var newbieRsp = await c.Request(10850, new CS_Newbie_Get_Data_Request(), 10851, SC_Newbie_Get_Data_Response.Parser,
                onPush: DrainParityPush);
            Check(newbieRsp.Result == 0 && newbieRsp.Newbies.Count > 0,
                $"CS_Newbie_Get_Data_Request failed or empty: {newbieRsp.Result}, count={newbieRsp.Newbies.Count}");

            var patrolCatalog = new PatrolMonsterPositionCatalog(resources.Tables);
            Check(patrolCatalog.Count >= 313, $"Expected >=313 patrol monster positions, got {patrolCatalog.Count}");
            var sampleBlocks = resources.Tables.Rows<Pb.Resource.P_PatrolMonsterClusterTable>()
                .Where(r => r.BlockID > 0)
                .Select(r => r.BlockID)
                .Distinct()
                .Take(5)
                .ToArray();
            var patrolReq = new CS_Patrol_Monster_Pos_Req();
            patrolReq.BlockList.Add(sampleBlocks);
            var patrolRsp = await c.Request(21503, patrolReq, 21504, SC_Patrol_Monster_Pos_Res.Parser,
                onPush: DrainParityPush);
            Check(patrolRsp.Result == 0 && patrolRsp.Monsters.Count > 0 &&
                  patrolRsp.Monsters.Any(m => m.Pos is { X: not 0 } or { Y: not 0 } or { Z: not 0 }),
                $"SC_Patrol_Monster_Pos_Res empty or zero positions: {patrolRsp.Monsters.Count}");

            var exposeSvc = new ExposeService();
            Check(exposeSvc.SubregionCount >= 11, $"Expected >=11 expose subregions, got {exposeSvc.SubregionCount}");

            var equipRsp = await c.Request(22000, new CS_Equipment_Data { Page = 1 }, 22001, SC_Equipment_Data.Parser,
                onPush: DrainParityPush);
            Check(equipRsp.Result == 0, $"CS_Equipment_Data failed: {equipRsp.Result}");

            var affInfo = await c.Request(22300, new CS_Req_Affinity_Info(), 22301, SC_Res_Affinity_Info.Parser,
                onPush: DrainParityPush);
            Check(affInfo.Result == 0 && affInfo.DailyInviteRemainingCnt == 3,
                $"Expected DailyInviteRemainingCnt=3, got {affInfo.DailyInviteRemainingCnt}");

            var firstCharUid = affInfo.AffinityList.First().CharUid;
            var inviteRsp = await c.Request(22333, new CS_Req_Affinity_Invite_Start
            {
                CharUid = firstCharUid, LocationId = 1, ScenarioId = 101
            }, 22334, SC_Res_Affinity_Invite_Start.Parser, onPush: DrainParityPush);
            Check(inviteRsp.Result == 0 && inviteRsp.DailyInviteRemainingCnt == 2,
                $"SC_Res_Affinity_Invite_Start mismatch: {inviteRsp}");

            var lettersRsp = await c.Request(23000, new CS_Letter_All_Req(), 23001, SC_Letter_All_Rsp.Parser,
                onPush: DrainParityPush);
            Check(lettersRsp.Result == 0 && lettersRsp.LetterDatas.Any(l => l.Id == 31150001),
                $"Expected starter letter 31150001, got {lettersRsp.LetterDatas.Count} letters");

            var houseRsp = await c.Request(20500, new CS_House_Info_Req(), 20501, SC_House_Info_Rsp.Parser,
                onPush: DrainParityPush);
            Check(houseRsp.Result == 0 && houseRsp.HouseList.Count >= 143,
                $"Expected >=143 houses in SC_House_Info_Rsp, got {houseRsp.HouseList.Count}");

            var vehRsp = await c.Request(24320, new CS_Vehicle_Data_Req(), 24321, SC_Vehicle_Data_Rsp.Parser,
                onPush: DrainParityPush);
            Check(vehRsp.Result == 0 && vehRsp.VehicleData.Owned.Count >= 1,
                $"Expected default owned vehicle, got {vehRsp}");

            var wantedRsp = await c.Request(21000, new CS_Wanted_Outside_Data(), 21001, SC_Wanted_Outside_Data.Parser,
                onPush: DrainParityPush);
            Check(wantedRsp.Result == 0, $"Wanted outside data failed: {wantedRsp.Result}");

            var balatroRsp = await c.Request(23620, new CS_Balatro_Query_Req(), 23621, SC_Balatro_Query_Rsp.Parser,
                onPush: DrainParityPush);
            Check(balatroRsp.Result == 0, $"Balatro query failed: {balatroRsp.Result}");

            var coffeeRsp = await c.Request(23500, new CS_Req_Coffee_Stage_Info(), 23501, SC_Res_Coffee_Stage_Info.Parser,
                onPush: DrainParityPush);
            Check(coffeeRsp.Result == 0, $"Coffee stage info failed: {coffeeRsp.Result}");

            var horseRsp = await c.Request(21607, new CS_Req_Horse_Track_Loading_Info(), 21608, SC_Res_Horse_Track_Loading_Info.Parser,
                onPush: DrainParityPush);
            Check(horseRsp.Result == 0, $"Horse track loading info failed: {horseRsp.Result}");

            var profileRsp = await c.Request(23900, new CS_Profile_Full_Data_Req(), 23901, SC_Profile_Full_Data_Rsp.Parser,
                onPush: DrainParityPush);
            Check(profileRsp.Result == 0 && profileRsp.ProfileData.Uid == roleId,
                $"Profile full data mismatch: {profileRsp}");

            await c.Request(10011, new CS_Role_Logout { RoleId = roleId }, 10012, SC_Role_Logout.Parser,
                onPush: DrainParityPush);
        }
        finally
        {
            await gateway.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
        Console.WriteLine("PASS  Official capture parity (SDK login, GlobalConf, HP/Liquid, WorldID track, trial teams, shop 199, savepoints, battle cipher #366, system queries)");
    }
}
