using Google.Protobuf;
using MongoDB.Driver;
using Pb.Network;
using SilverPalace.Database;
using SilverPalace.Diagnostics.Replay;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Login;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

internal static class ReplayChecks
{
    public static async Task Run(ResourceCatalog catalog, IMongoDatabase db)
    {
        var dbName = $"sp_replay_check_{Guid.NewGuid():N}";
        var replayDb = db.Client.GetDatabase(dbName);
        var tempCfg = Directory.CreateTempSubdirectory("sp-replay-check-cfg-");
        try
        {
            var store = new MongoPlayerStore(replayDb, catalog.ContentHash);
            var accountStore = new MongoAccountStore(replayDb, TimeProvider.System);
            var clock = TimeProvider.System;
            var world = new WorldSessions(clock);
            await using var dispatcher = new PlayerDispatcher();
            var maps = new MapService(catalog.Tables);
            var characters = new CharacterService(catalog.Tables);
            var motives = new MotiveService(catalog.Tables, characters, clock);
            var quests = new QuestService(catalog.Tables, clock, characters, motives);
            var teams = new TeamService(catalog.Tables, characters);
            var battle = new BattleService(catalog.Tables, characters, clock);
            var actSchedule = new ActivityScheduleService(catalog.Tables, clock, Path.Combine(tempCfg.FullName, "activity.json"));
            var gachaSchedule = new GachaScheduleService(catalog.Tables, clock, Path.Combine(tempCfg.FullName, "gacha.json"));
            var gameplay = new GameplayService(store, catalog.Tables, quests, characters, teams, motives, clock, new MailOptions(), actSchedule, gachaSchedule);
            var login = new LoginService(store, dispatcher, world, catalog.Tables, clock);
            var handlers = new GameHandlers(login, maps, gameplay, catalog.Tables, clock, accountStore);
            var router = new CommandRouter(catalog, login, handlers, gameplay, motives, battle);

            using var session = router.Open(777);

            async Task<CSMsgPkg[]> Send(Cmd cmd, IMessage body)
            {
                var req = new CSMsgPkg { Head = new CSMsgHead { Version = 1, Cmd = (uint)cmd }, Body = body.ToByteString() };
                var replies = await router.DispatchAsync(session, req);
                Assert(replies.All(r => r.Head.Cmd != (uint)Cmd.ScForbiddenCmdResponse),
                    $"Command {cmd} ({(uint)cmd}) unexpectedly returned 121 Forbidden");
                return replies;
            }

            // Login & create role
            await Send(Cmd.CsAccountLogin, new CS_Account_Login { Userid = ByteString.CopyFromUtf8("replay_check_acc") });
            var createRsp = (await Send(Cmd.CsCreateRole, new CS_Create_Role { RoleName = ByteString.CopyFromUtf8("Tester") }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScCreateRole);
            var roleId = SC_Create_Role.Parser.ParseFrom(createRsp.Body).BriefRole.RoleId;
            await Send(Cmd.CsRoleLogin, new CS_Role_Login { RoleId = roleId });

            // 1. Character heal (10128)
            var healReplies = await Send(Cmd.CsCharacterHealReq, new CS_Character_Heal_Req());
            Assert(healReplies.Any(r => r.Head.Cmd == (uint)Cmd.ScCharacterHealRes), "10129 missing");
            Assert(healReplies.Any(r => r.Head.Cmd == (uint)Cmd.ScOutsideAttribNtf), "20802 missing on heal");

            // 2. Case video mark (10717)
            var vidReplies = await Send(Cmd.CsCaseMarkVideoPlayedReq, new CS_Case_Mark_Video_Played_Req { CaseId = 1001, VideoPlayid = 1001100 });
            var vidRsp = SC_Case_Mark_Video_Played_Rsp.Parser.ParseFrom(vidReplies.Single(r => r.Head.Cmd == (uint)Cmd.ScCaseMarkVideoPlayedRsp).Body);
            Assert(vidRsp.Result == 0 && vidRsp.VideoPlayid == 1001100, "10718 mismatch");

            // 3. Urban Memory Observe (10812) + region progress update (21205) + intel coin notify (23409)
            var obsReplies = await Send(Cmd.CsUrbanMemoryObserveRequest, new CS_Urban_Memory_Observe_Request { ObserveCfgId = 1010043 });
            var obsRsp = SC_Urban_Memory_Observe_Response.Parser.ParseFrom(obsReplies.Single(r => r.Head.Cmd == (uint)Cmd.ScUrbanMemoryObserveResponse).Body);
            Assert(obsRsp.Result == 0 && obsRsp.ObserveState == EnmObserveCollectibleState.EnmOcsFullyObserved, "10813 mismatch");
            Assert(obsReplies.Any(r => r.Head.Cmd == (uint)Cmd.ScIntelCoinEarnedNtf), "23409 missing on observe");
            Assert(obsReplies.Any(r => r.Head.Cmd == (uint)Cmd.ScSubRegionUpdateNtf), "21205 missing on observe");

            // 4. Newbie query + claim (10850 / 10855)
            await Send(Cmd.CsNewbieGetDataRequest, new CS_Newbie_Get_Data_Request());
            var nbRsp = SC_Newbie_Claim_Newbie_Reward_Response.Parser.ParseFrom(
                (await Send(Cmd.CsNewbieClaimNewbieRewardRequest, new CS_Newbie_Claim_Newbie_Reward_Request { NewbieId = 102 }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScNewbieClaimNewbieRewardResponse).Body);
            Assert(nbRsp.Result == 0 && nbRsp.NewbieId == 102, "10856 mismatch");

            // 5. Dungeons unlock/enter/finish/reward (20212 / 20202 / 20204 / 22600)
            await Send(Cmd.CsDungeonsGroupUnlockReq, new CS_Dungeons_Group_Unlock_Req { DungeonsGroupId = 20101 });
            await Send(Cmd.CsDungeonsEnter, new CS_Dungeons_Enter { DungeonsId = 201011, RewardSelectDropId = 332101, ContinuousTimes = 1 });
            await Send(Cmd.CsDungeonsFinish, new CS_Dungeons_Finish { DungeonsId = 201011, Victory = true });
            var rewReplies = await Send(Cmd.CsGetReward, new CS_Get_Reward { Method = 1, Id = new RewardId { BusinessType = 1, BusinessParam = 201011 } });
            Assert(rewReplies.Any(r => r.Head.Cmd == (uint)Cmd.ScGetReward), "22601 missing");

            // 6. Achievement claim (20452)
            await Send(Cmd.CsAchievementClaimReward, new CS_Achievement_Claim_Reward { AllAchievementIds = { 10101 } });

            // 7. Daily Mission claim + reward (21152 / 21154)
            var dmClaim = SC_Daily_Mission_ActivePoint_Claim.Parser.ParseFrom(
                (await Send(Cmd.CsDailyMissionActivepointClaim, new CS_Daily_Mission_ActivePoint_Claim { MissionId = 1 }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDailyMissionActivepointClaim).Body);
            Assert(dmClaim.ActivePoint >= 20, "21153 active point missing");
            await Send(Cmd.CsDailyMissionRewardClaim, new CS_Daily_Mission_Reward_Claim());

            // 8. Affinity (22300 / 22304 / 22308 / 22310 / 22312 / 22316 / 22318 / 22328 / 22335)
            var affList = SC_Res_Affinity_Info.Parser.ParseFrom(
                (await Send(Cmd.CsReqAffinityInfo, new CS_Req_Affinity_Info()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScResAffinityInfo).Body);
            Assert(affList.AffinityList.Count > 0, "22301 empty");
            var charUid = affList.AffinityList[0].CharUid;
            await Send(Cmd.CsReqAffinityAssistant, new CS_Req_Affinity_Assistant { CharUid = charUid, AssistantPos = 2 });
            await Send(Cmd.CsReqAffinityReward, new CS_Req_Affinity_Reward { CharUid = charUid });
            await Send(Cmd.CsReqAffinityEvent, new CS_Req_Affinity_Event { CharUid = charUid, EventType = 5, Count = 1 });
            await Send(Cmd.CsReqAffinityCoupleAction, new CS_Req_Affinity_Couple_Action { CharUid = charUid, CoupleActionId = 100000 });
            await Send(Cmd.CsReqAffinityReadStage, new CS_Req_Affinity_Read_Stage { CharUid = charUid, ReadStage = 1 });
            await Send(Cmd.CsReqAffinityReadIntel, new CS_Req_Affinity_Read_Intel { CharUid = charUid, IntelIds = { 1004001 } });
            await Send(Cmd.CsReqAffinityMemoirEventList, new CS_Req_Affinity_Memoir_Event_List());
            await Send(Cmd.CsReqAffinityRollbackTask, new CS_Req_Affinity_Rollback_Task());

            // 9. Letters (23003 / 23005 / 23009)
            await Send(Cmd.CsLetterMarkPageOpenedReq, new CS_Letter_Mark_Page_Opened_Req());
            await Send(Cmd.CsLetterReadReq, new CS_Letter_Read_Req { LetterId = 31150007 });
            var replyLetter = SC_Letter_Reply_Rsp.Parser.ParseFrom(
                (await Send(Cmd.CsLetterReplyReq, new CS_Letter_Reply_Req { LetterId = 31150007, OptionId = 5001 }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScLetterReplyRsp).Body);
            Assert(replyLetter.LetterData.State == EnmLetterState.Replied, "23006 state mismatch");

            // 10. Intel center upgrade (23412) — give enough intel coins first via observe
            await Send(Cmd.CsIntelCenterInfoReq, new CS_Intel_Center_Info_Req());

            // 11. Store (24050)
            var storeRsp = SC_Store_Goods_List_Rsp.Parser.ParseFrom(
                (await Send(Cmd.CsStoreGoodsListReq, new CS_Store_Goods_List_Req { ChargeType = 3 }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScStoreGoodsListRsp).Body);
            Assert(storeRsp.Result == 0 && storeRsp.Goods.Count > 0, "24051 store goods empty");

            // 12. Big Month Card (24161 / 24150 / 24157 / 24155)
            await Send(Cmd.CsBigMonthCardPeriodReq, new CS_Big_Month_Card_Period_Req());
            await Send(Cmd.CsBigMonthCardDataReq, new CS_Big_Month_Card_Data_Req());
            await Send(Cmd.CsBigMonthCardClaimEventExpReq, new CS_Big_Month_Card_Claim_Event_Exp_Req { ClaimAuto = true });
            await Send(Cmd.CsBigMonthCardClaimAwardReq, new CS_Big_Month_Card_Claim_Award_Req { Level = 1, ClaimAuto = true });

            // 13. Blindbox draw (24482) — unlock ActivityUI (16) and Blindbox feature (49) first.
            var (bbView, bbState) = store.LoadGameplay(checked((long)roleId));
            bbState!.UnlockedFeatures.Add(16);
            bbState.UnlockedFeatures.Add(49);
            store.SaveGameplay(bbView, bbState, new Dictionary<uint, long>(), null);
            var bbRsp = SC_Blindbox_Draw_Rsp.Parser.ParseFrom(
                (await Send(Cmd.CsBlindboxDrawReq, new CS_Blindbox_Draw_Req { ActivityId = 1020 }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScBlindboxDrawRsp).Body);
            Assert(bbRsp.Result == 0 && bbRsp.DrawRecord.DropId != 0, "24483 draw mismatch");

            // 14. BattleDataCipher 20909 rows cover all 27 official AttrIds + all 128 exported client AttrIds
            var bmPath = Path.Combine(catalog.Tables.SnapshotDirectory!, "BattleMonsters.json");
            Assert(File.Exists(bmPath), $"Missing {bmPath}");
            var attrCatalog = new MonsterAttributeCatalog(catalog.Tables);
            Assert(attrCatalog.MappedAttributeCount >= 128,
                $"Expected >= 128 mapped client AttrIds in BattleMonsters.json, got {attrCatalog.MappedAttributeCount}");

            uint[] officialAttrIds =
            [
                4, 5, 6, 7, 15, 17, 101, 102, 103, 104, 1101, 1106,
                30001, 30003, 30010, 30020, 31001, 31002, 31003, 31004, 31005, 31006, 31010,
                32001, 32003, 32004, 33002, 33003, 33004, 34001, 34002, 34003,
                35001, 35002, 35003, 35004, 35007,
                36001, 36002, 36003, 36004, 36005, 36006, 36007, 36008, 37001,
                39001, 42001, 42002, 42010, 42011, 42012, 43001,
                70101, 71001, 72001, 73001, 73002, 73003, 75001, 76002, 77001, 78001, 78002,
                80101, 80201, 100011
            ];
            var allAttrIds = attrCatalog.KnownAttributeIds.ToArray();
            Assert(officialAttrIds.All(id => allAttrIds.Contains(id)), "KnownAttributeIds missing official AttrId");

            var bdReq = new CS_Get_Battle_Data_Req { BattleKey = 1, PlayData = new PBBattlePlayData() };
            bdReq.PlayData.AttrIds.Add(allAttrIds);
            var bdRsp = SC_Get_Battle_Data_Rsp.Parser.ParseFrom(
                (await Send(Cmd.CsGetBattleDataReq, bdReq)).Single(r => r.Head.Cmd == (uint)Cmd.ScGetBattleDataRsp).Body);
            Assert(bdRsp.Data.Count == allAttrIds.Length,
                $"20909 count mismatch: got {bdRsp.Data.Count}, expected {allAttrIds.Length}");

            var decodedHp = new Dictionary<uint, long>();
            foreach (var entry in bdRsp.Data)
            {
                var plain = BattleDataCipher.Decrypt(roleId, GameHandlers.ServerWorldId, entry.AttrId, entry.Data.Span);
                Assert(plain.Length > 0, $"20909 decrypt empty for {entry.AttrId}");
                var tags = DecodeVarintTags(plain);
                Assert(tags.TryGetValue(2, out var tagAttrId) && tagAttrId == entry.AttrId,
                    $"20909 tag 2 mismatch for {entry.AttrId}");
                Assert(tags.TryGetValue(4, out var maxHp) && maxHp > 0,
                    $"20909 tag 4 MAXHP invalid for {entry.AttrId}");
                decodedHp[entry.AttrId] = maxHp;
            }

            // Tier differentiation on uncaptured AttrIds + newly captured official Boss/TBoss rows
            Assert(decodedHp[30002] == 279, $"Expected Normal standard 30002 HP=279, got {decodedHp[30002]}");
            Assert(decodedHp[31005] == 465, $"Expected Normal medium 31005 HP=465, got {decodedHp[31005]}");
            Assert(decodedHp[38001] == 931, $"Expected Elite 38001 HP=931, got {decodedHp[38001]}");
            Assert(decodedHp[72002] == 4565, $"Expected SBoss 72002 HP=4565, got {decodedHp[72002]}");
            Assert(decodedHp[1] == 7000 && decodedHp[9005] == 7000 && decodedHp[79001] == 7000,
                $"Expected uncaptured Boss/TBoss HP=7000 (1={decodedHp[1]}, 9005={decodedHp[9005]}, 79001={decodedHp[79001]})");
            Assert(decodedHp[36003] == 465 && decodedHp[72001] == 1862,
                $"Expected official 36003 HP=465 and 72001 HP=1862, got 36003={decodedHp[36003]}, 72001={decodedHp[72001]}");
            Assert(decodedHp[75001] == 1862 && decodedHp[80101] == 2421,
                $"Expected official 75001 HP=1862 and 80101 HP=2421, got 75001={decodedHp[75001]}, 80101={decodedHp[80101]}");
            Assert(decodedHp[70101] == 2400 && decodedHp[71001] == 1862,
                $"Expected official 70101 HP=2400 and 71001 HP=1862, got 70101={decodedHp[70101]}, 71001={decodedHp[71001]}");

            // WorldLevel > 1 invariance (no double-scaling; client sub_145F5A3B0 applies growth)
            var wl4Normal = attrCatalog.BuildRow(30001, worldLevel: 4).ToDictionary(p => p.Tag, p => p.Value);
            var wl4Elite = attrCatalog.BuildRow(38001, worldLevel: 4).ToDictionary(p => p.Tag, p => p.Value);
            Assert(wl4Normal[4] == 279, $"Expected WorldLevel=4 official 30001 base HP=279, got {wl4Normal[4]}");
            Assert(wl4Elite[4] == 931, $"Expected WorldLevel=4 uncaptured 38001 base HP=931, got {wl4Elite[4]}");

            // 15. Regression tests for Bug 1 (PatrolMonster cooldowns & 21502 NTF)
            var patrolLeave = await Send(Cmd.CsLeaveBattle, new CS_Leave_Battle
            {
                BattleType = EBattleType.EnmBattleTypePatrol,
                BattleResult = EBattleResultType.EnmBattleResultTypeSuccess,
                BattleInstId = 11410306
            });
            var patrolNtfPkg = patrolLeave.FirstOrDefault(r => r.Head.Cmd == (uint)Cmd.ScPatrolMonsterNtf);
            Assert(patrolNtfPkg != null, "21502 SC_Patrol_Monster_Ntf missing after patrol victory");
            var patrolNtf = SC_Patrol_Monster_Ntf.Parser.ParseFrom(patrolNtfPkg!.Body);
            Assert(patrolNtf.MonsterId == 11410306 && !patrolNtf.CdIsOk, "21502 payload mismatch");
            var patrolReqRsp = SC_Patrol_Monster_Res.Parser.ParseFrom(
                (await Send(Cmd.CsPatrolMonsterReq, new CS_Patrol_Monster_Req()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScPatrolMonsterRes).Body);
            Assert(patrolReqRsp.CdMonsters.Contains(11410306u), "21501 cd_monsters missing defeated cluster 11410306");

            // 16. Regression tests for Bug 2 (Tutorial dungeon trial teams, Kind.DungeonConfig = 8)
            var tutEnter = await Send(Cmd.CsDungeonsEnter, new CS_Dungeons_Enter { DungeonsId = 301008, ContinuousTimes = 1 });
            Assert(tutEnter.Any(r => r.Head.Cmd == (uint)Cmd.ScTmpCharacterAddNtf),
                "23302 SC_TmpCharacter_Add_Ntf missing on entering tutorial dungeon 301008");
            await Send(Cmd.CsEnterMap, new CS_Enter_Map { RoleId = roleId, MapId = 203001001001 });
            await Send(Cmd.CsFinEnterMap, new CS_Fin_Enter_Map { RoleId = roleId, MapId = 203001001001 });
            var tutTrials = SC_TmpCharacter_List_Rsp.Parser.ParseFrom(
                (await Send(Cmd.CsTmpCharacterListReq, new CS_TmpCharacter_List_Req()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScTmpCharacterListRsp).Body);
            Assert(tutTrials.List.Count > 0, "23301 trial list empty inside tutorial dungeon 301008");
            var tutTeams = SC_Character_Teams.Parser.ParseFrom(
                (await Send(Cmd.CsCharacterTeams, new CS_Character_Teams()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScCharacterTeams).Body);
            Assert(tutTeams.CurTeam.TeamType == (int)EnmTmpTeamType.DungeonConfig && tutTeams.CurTeam.TeamSrc.Src == 16,
                $"Expected DungeonConfig(8) src=16 inside 301008, got type={tutTeams.CurTeam.TeamType} src={tutTeams.CurTeam.TeamSrc?.Src}");
            // Verify defeat returns 1602 (EnmTextDungeonsFail)
            var tutFail = SC_Dungeons_Finish.Parser.ParseFrom(
                (await Send(Cmd.CsDungeonsFinish, new CS_Dungeons_Finish { DungeonsId = 301008, Victory = false, Leave = true }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDungeonsFinish).Body);
            Assert(tutFail.Result == (int)EnmTextCode.EnmTextDungeonsFail, $"Expected 1602 on dungeon defeat, got {tutFail.Result}");
            // Verify victory settles & trailing leave returns cached victory
            var tutWin = SC_Dungeons_Finish.Parser.ParseFrom(
                (await Send(Cmd.CsDungeonsFinish, new CS_Dungeons_Finish { DungeonsId = 301008, Victory = true }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDungeonsFinish).Body);
            Assert(tutWin.Result == 0 && tutWin.RewardList.Count > 0, "Tutorial dungeon 301008 victory should grant first-pass direct rewards");
            var tutTrailLeave = SC_Dungeons_Finish.Parser.ParseFrom(
                (await Send(Cmd.CsDungeonsFinish, new CS_Dungeons_Finish { DungeonsId = 301008, Victory = false, Leave = true }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDungeonsFinish).Body);
            Assert(tutTrailLeave.Result == 0, "Trailing leave after tutorial victory should return settled victory response");
            await Send(Cmd.CsEnterMap, new CS_Enter_Map { RoleId = roleId, MapId = 100001001001 });
            var leaveTutMap = await Send(Cmd.CsFinEnterMap, new CS_Fin_Enter_Map { RoleId = roleId, MapId = 100001001001 });
            Assert(leaveTutMap.Any(r => r.Head.Cmd == (uint)Cmd.ScTmpCharacterDelNtf),
                "23303 SC_TmpCharacter_Del_Ntf missing when exiting tutorial dungeon map");
            var afterTutTeams = SC_Character_Teams.Parser.ParseFrom(
                (await Send(Cmd.CsCharacterTeams, new CS_Character_Teams()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScCharacterTeams).Body);
            Assert(afterTutTeams.CurTeam.TeamType == 0, $"Expected TeamType=0 after exiting tutorial map, got {afterTutTeams.CurTeam.TeamType}");

            // 17. Regression tests for Bug 3 (Riding unlock SubType=129 + CostCoin MoneyType->ItemID)
            var (rideView, rideState) = store.LoadGameplay(checked((long)roleId));
            store.SaveGameplay(rideView, rideState!, new Dictionary<uint, long>
            {
                [22100001] = 10,
                [21100008] = 10000
            }, null);
            foreach (uint nodeId in new uint[] { 1001, 1002, 1003 })
            {
                var upRsp = SC_WorldSkillTree_Upgrade_Node_Rsp.Parser.ParseFrom(
                    (await Send(Cmd.CsWorldSkillTreeUpgradeNodeReq,
                        new CS_WorldSkillTree_Upgrade_Node_Req { TreeType = 2, NodeId = nodeId }))
                    .Single(r => r.Head.Cmd == (uint)Cmd.ScWorldSkillTreeUpgradeNodeRsp).Body);
                Assert(upRsp.Result == 0, $"WorldSkillTree node {nodeId} upgrade failed with {upRsp.Result}");
            }
            var (afterRideView, _) = store.LoadGameplay(checked((long)roleId));
            Assert(afterRideView.Inventory.GetValueOrDefault(21100008u) == 5000,
                $"Expected CostCoin 17:5000 to deduct 21100008 to 5000, got {afterRideView.Inventory.GetValueOrDefault(21100008u)}");
            var unlockRsp = SC_Unlock_Data_Get.Parser.ParseFrom(
                (await Send(Cmd.CsUnlockDataGet, new CS_Unlock_Data_Get()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScUnlockDataGet).Body);
            Assert(unlockRsp.UnlockFeatureList.Any(f => f.FeatureId == 50),
                "Feature 50 (Ride) did not unlock after learning riding node 1001");

            // 18. Regression tests for Bug 4 (Breakthrough dungeon 207004 preset CheckSource(9), PlayId!=0, Quest 31100 completion & WorldLevel 1->2)
            var (btView, btState) = store.LoadGameplay(checked((long)roleId));
            var mainChar = btState!.Characters.Owned[btState.Characters.MainInstanceId];
            var btPresetRsp = SC_Character_Update_Tmp_Team.Parser.ParseFrom(
                (await Send(Cmd.CsCharacterUpdateTmpTeam, new CS_Character_Update_Tmp_Team
                {
                    TeamType = (int)EnmTmpTeamType.Dungeon,
                    TmpTeamData =
                    {
                        new TmpTeamData
                        {
                            TeamSrc = new TeamSrc { Src = 9 },
                            TeamData = new TeamData
                            {
                                TeamId = 0,
                                MemberData =
                                {
                                    new TeamMemberData { MemberSlotId = 1, InstId = mainChar.InstId, CharacterId = mainChar.CharacterId }
                                }
                            }
                        }
                    }
                }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScCharacterUpdateTmpTeam).Body);
            Assert(btPresetRsp.Result == 0, $"Dungeon preset for DungeonTypeID=9 failed with {btPresetRsp.Result}");

            (btView, btState) = store.LoadGameplay(checked((long)roleId));
            btState!.TeamLevel = 20;
            btState.WorldLevel = 1;
            btState.Quests.Active.RemoveAll(q => q.Key == new QuestKey(1, 31100));
            btState.Quests.Finished.Remove(new QuestKey(1, 31100));
            btState.Quests.Active.Add(new QuestProgress { Key = new QuestKey(1, 31100), Step = 31100007, Activated = true });
            store.SaveGameplay(btView, btState, new Dictionary<uint, long>(), null);

            await Send(Cmd.CsDungeonsEnter, new CS_Dungeons_Enter { DungeonsId = 207004, RewardSelectDropId = 606001, ContinuousTimes = 1 });
            await Send(Cmd.CsEnterMap, new CS_Enter_Map { RoleId = roleId, MapId = 240001001001 });
            await Send(Cmd.CsFinEnterMap, new CS_Fin_Enter_Map { RoleId = roleId, MapId = 240001001001 });
            var btAlready = SC_Dungeons_Enter_Already.Parser.ParseFrom(
                (await Send(Cmd.CsDungeonsEnterAlready, new CS_Dungeons_Enter_Already()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDungeonsEnterAlready).Body);
            Assert(btAlready.DungeonsInfo != null && btAlready.DungeonsInfo.DungeonsId == 207004 && btAlready.DungeonsInfo.PlayId != 0,
                "20210 SC_Dungeons_Enter_Already missing non-zero PlayId for 207004");
            var btTeams = SC_Character_Teams.Parser.ParseFrom(
                (await Send(Cmd.CsCharacterTeams, new CS_Character_Teams()))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScCharacterTeams).Body);
            Assert(btTeams.CurTeam.TeamType == (int)EnmTmpTeamType.Dungeon && btTeams.CurTeam.TeamSrc.Src == 9,
                $"Expected Dungeon(2) src=9 inside 207004, got type={btTeams.CurTeam.TeamType} src={btTeams.CurTeam.TeamSrc?.Src}");
            var btFinish = SC_Dungeons_Finish.Parser.ParseFrom(
                (await Send(Cmd.CsDungeonsFinish, new CS_Dungeons_Finish { DungeonsId = 207004, Victory = true }))
                .Single(r => r.Head.Cmd == (uint)Cmd.ScDungeonsFinish).Body);
            Assert(btFinish.Result == 0 && btFinish.TeamLvBefore == 1 && btFinish.TeamLvAfter == 2 && btFinish.RewardList.Count == 9,
                $"207004 finish mismatch: res={btFinish.Result} lv={btFinish.TeamLvBefore}->{btFinish.TeamLvAfter} rewards={btFinish.RewardList.Count}");
            var (_, afterBtState) = store.LoadGameplay(checked((long)roleId));
            Assert(afterBtState!.Quests.Finished.Contains(new QuestKey(1, 31100)) && afterBtState.WorldLevel == 2,
                $"Expected Quest 31100 finished & WorldLevel=2 after 207004, got wl={afterBtState.WorldLevel}");

            // 19. Verify ReplayRunner loads and runs official 20261226 capture cleanly if present
            const string officialPath = @"F:\SilverPalaceLauncherCN\Silver Palace\SilverPS\captures\official\packets\20261226_190847_672_p13332_s0001.jsonl";
            if (File.Exists(officialPath))
            {
                var repDbName = $"sp_replay_official_{Guid.NewGuid():N}";
                var repDb = db.Client.GetDatabase(repDbName);
                try
                {
                    var report = await ReplayRunner.ExecuteCaptureAsync(
                        officialPath, catalog, HotUpdateCatalog.Empty, repDb,
                        new ReplayOptions { SeedState = true, StrictMissing = true });
                    Console.WriteLine(
                        $"INFO  Official replay 20261226: tx={report.TotalTransactions} PASS={report.PassCount} WARN={report.WarnCount} MISSING={report.MissingCount} FAIL={report.FailCount}");
                    Assert(report.MissingCount == 0, $"Expected 0 MISSING commands, got {report.MissingCount}");
                }
                finally
                {
                    try { db.Client.DropDatabase(repDbName); } catch { }
                }
            }
        }
        finally
        {
            try { db.Client.DropDatabase(dbName); } catch { }
            try { tempCfg.Delete(recursive: true); } catch { }
        }
    }

    private static Dictionary<int, long> DecodeVarintTags(byte[] plain)
    {
        var result = new Dictionary<int, long>();
        using var input = new CodedInputStream(plain);
        uint rawTag;
        while ((rawTag = input.ReadTag()) != 0)
        {
            var fieldNumber = WireFormat.GetTagFieldNumber(rawTag);
            var wireType = WireFormat.GetTagWireType(rawTag);
            if (wireType == WireFormat.WireType.Varint)
                result[fieldNumber] = input.ReadInt64();
            else
                input.SkipLastField();
        }
        return result;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception($"ReplayChecks: {message}");
    }
}
