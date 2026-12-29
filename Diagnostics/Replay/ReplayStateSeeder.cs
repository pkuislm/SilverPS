using System.Globalization;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Teams;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Diagnostics.Replay;

public sealed record ReplaySeedSummary(
    bool Seeded,
    string Reason,
    long RoleId,
    string AccountId,
    ulong MapId,
    int OwnedCharacters,
    int Motives,
    int Items,
    int ActiveQuests,
    int FinishedQuests,
    int UnlockedSubRegions);

public static class ReplayStateSeeder
{
    public static ReplaySeedSummary TrySeedFromCapture(
        LoadedCapture capture,
        IMongoDatabase db,
        ResourceCatalog catalog,
        ReplayTimeProvider clock)
    {
        if (capture.CreatesNewRole)
            return Empty("抓包包含创角请求 (CS_Create_Role)，从空账号开始回放");
        if (capture.RecordedRoleId is not > 0)
            return Empty("抓包中未检测到 RoleId，跳过快照注入");

        var roleId = checked((long)capture.RecordedRoleId.Value);
        var state = new GameplayState();
        var inventory = new Dictionary<uint, long>();
        var currencyToItem = catalog.Tables.Rows<P_MoneyTable>()
            .Where(static m => m.ItemID != 0)
            .ToDictionary(static m => m.MoneyType, static m => m.ItemID);

        string? heiToken = null;
        string? channelToken = null;
        string? channelUid = null;
        string? udid = null;
        string? channelName = null;
        string? userPlatform = null;
        string accountId = capture.RecordedAccountId ?? $"replay_{roleId}";

        var roleName = "Detective";
        var secondName = "";
        var gender = 0;
        ulong mapId = 0;
        ulong worldMapId = 0;

        // Track which systems have already ingested their first authoritative snapshot
        // so later mutations don't leak back into the initial seed.
        var seen = new HashSet<uint>();

        foreach (var pkt in capture.Packets)
        {
            if (!pkt.FromServer && pkt.CmdId == (uint)Cmd.CsAccountLogin && !seen.Contains((uint)Cmd.CsAccountLogin))
            {
                seen.Add((uint)Cmd.CsAccountLogin);
                try
                {
                    var req = CS_Account_Login.Parser.ParseFrom(pkt.Package.Body);
                    if (!req.HeiToken.IsEmpty) heiToken = req.HeiToken.ToStringUtf8();
                    if (!req.ChannelToken.IsEmpty) channelToken = req.ChannelToken.ToStringUtf8();
                    if (!req.ChannelUid.IsEmpty) channelUid = req.ChannelUid.ToStringUtf8();
                    if (!req.Udid.IsEmpty) udid = req.Udid.ToStringUtf8();
                    if (!req.ChannelName.IsEmpty) channelName = req.ChannelName.ToStringUtf8();
                    if (!req.UserPlatform.IsEmpty) userPlatform = req.UserPlatform.ToStringUtf8();
                    if (!req.Userid.IsEmpty) accountId = req.Userid.ToStringUtf8();
                }
                catch { }
                continue;
            }

            if (!pkt.FromServer) continue;
            if (seen.Contains(pkt.CmdId)) continue;

            try
            {
                switch ((Cmd)pkt.CmdId)
                {
                    case Cmd.ScAccountLogin:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Account_Login.Parser.ParseFrom(pkt.Package.Body);
                        if (!rsp.Userid.IsEmpty) accountId = rsp.Userid.ToStringUtf8();
                        break;
                    }
                    case Cmd.ScRoleLogin:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Role_Login.Parser.ParseFrom(pkt.Package.Body);
                        if (mapId == 0 && rsp.MapId != 0) mapId = rsp.MapId;
                        if (rsp.CurrentSavepoint != 0) state.CurrentSavepoint = rsp.CurrentSavepoint;
                        break;
                    }
                    case Cmd.ScFinEnterMap:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Fin_Enter_Map.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.MapId != 0) mapId = rsp.MapId;
                        if (rsp.WorldMapId != 0) worldMapId = rsp.WorldMapId;
                        if (rsp.CurrentSavepoint != 0) state.CurrentSavepoint = rsp.CurrentSavepoint;
                        state.UnlockedSavepoints.UnionWith(rsp.UnlockedSavepoints);
                        state.UnlockedTeleports.UnionWith(rsp.UnlockedTeleportIdList);
                        if (rsp.RoleInfo?.MapInfo != null)
                        {
                            state.GameMinutes = rsp.RoleInfo.MapInfo.CurrentGametime;
                            state.Weather = rsp.RoleInfo.MapInfo.CurrentWeather;
                        }
                        if (rsp.RoleInfo?.BaseInfo is { } bi)
                        {
                            if (!bi.RoleName.IsEmpty) roleName = bi.RoleName.ToStringUtf8();
                            if (!bi.SecondRoleName.IsEmpty) secondName = bi.SecondRoleName.ToStringUtf8();
                            gender = (int)bi.Gender;
                            if (bi.LevelData != null)
                            {
                                state.TeamLevel = Math.Max(1u, bi.LevelData.TeamLevel);
                                state.TeamExp = bi.LevelData.TeamExp;
                                state.WorldLevel = Math.Max(1u, bi.LevelData.WorldLevelCur);
                            }
                            foreach (var money in bi.Money)
                            {
                                if (currencyToItem.TryGetValue(money.Type, out var itemId) && money.Amount > 0)
                                    inventory[itemId] = money.Amount;
                            }
                            foreach (var attr in bi.PlayerAttr)
                            {
                                if (attr.AttrType == (int)PlayerAttrType.EnmPlayerAttrSatiety)
                                    state.Satiety = attr.ValueUint32;
                                else if (attr.AttrType == (int)PlayerAttrType.EnmPlayerAttrStaminaCur)
                                    state.Stamina = attr.ValueUint32;
                                else if (attr.AttrType == (int)PlayerAttrType.EnmPlayerAttrStaminaFulltime)
                                    state.StaminaFullTime = attr.ValueInt64;
                            }
                        }
                        if (rsp.TaskData != null)
                            SeedTaskData(state, rsp.TaskData);
                        break;
                    }
                    case Cmd.ScItemBagGetList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Item_Bag_Get_List.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var item in rsp.Items)
                            if (item.ItemId != 0 && item.ItemNum > 0)
                                inventory[item.ItemId] = item.ItemNum;
                        break;
                    }
                    case Cmd.ScResCharacterList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Character_List_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var c in rsp.List)
                        {
                            var owned = new OwnedCharacter
                            {
                                InstId = c.InstId,
                                CharacterId = c.CharacterId,
                                Level = Math.Max(1u, c.Level),
                                Exp = c.Exp,
                                BreakLevel = c.BreakLevel,
                                MotiveUniqId = c.MotiveUniqId,
                                SkinId = c.SkinId
                            };
                            owned.ClaimedBreakLevels.UnionWith(c.ClaimedBreakLvs);
                            state.Characters.Owned[c.InstId] = owned;
                            if (c.CharacterId is 1001 or 1002 && state.Characters.MainInstanceId == 0)
                                state.Characters.MainInstanceId = c.InstId;
                        }
                        if (state.Characters.MainInstanceId == 0 && state.Characters.Owned.Count > 0)
                            state.Characters.MainInstanceId = state.Characters.Owned.Keys.First();
                        state.Characters.AttributeScale = 10000;
                        break;
                    }
                    case Cmd.ScTalentQuery:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Talent_Query.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var info in rsp.Infos)
                        {
                            if (!state.Characters.Owned.TryGetValue(info.InstId, out var ch)) continue;
                            foreach (var node in info.Nodes)
                                ch.Talents[node.NodeId] = node.Level;
                        }
                        break;
                    }
                    case Cmd.ScConstellationQueryRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Constellation_Query_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var elem in rsp.ConstellationElems)
                        {
                            if (!state.Characters.Owned.TryGetValue(elem.UniqueId, out var ch)) continue;
                            ch.Points.Clear();
                            ch.Points.AddRange(elem.Points);
                        }
                        break;
                    }
                    case Cmd.ScCharacterGuideBookRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Character_Guide_Book_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        state.Characters.GuideTarget = rsp.CharacterId;
                        state.Characters.MaterialSwitch = rsp.MaterialSwitchState;
                        break;
                    }
                    case Cmd.ScMotiveQuery:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Motive_Query.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var m in rsp.MotiveElems)
                        {
                            if (m.MotiveUniqId > state.Motives.LastId)
                                state.Motives.LastId = m.MotiveUniqId;
                            state.Motives.Owned[m.MotiveUniqId] = new OwnedMotive
                            {
                                Uid = m.MotiveUniqId,
                                MotiveId = m.MotiveId,
                                Level = Math.Max(1u, m.Level),
                                Exp = m.Exp,
                                BreakLevel = m.BreakLevel,
                                Refine = m.Refine,
                                Locked = m.LockState != 0,
                                SkinId = m.SkinId,
                                ClaimTime = m.ClaimTime
                            };
                        }
                        break;
                    }
                    case Cmd.ScCharacterTeams:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Character_Teams.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.CurTeam?.TeamData != null && rsp.CurTeam.TeamData.TeamId != 0)
                            state.Teams.Current = rsp.CurTeam.TeamData.TeamId;
                        if (rsp.CurTeam != null && rsp.CurTeam.UsingMemberSlot != 0)
                            state.Teams.Foreground = rsp.CurTeam.UsingMemberSlot;
                        foreach (var t in rsp.Teams)
                        {
                            var team = new SavedTeam { Id = t.TeamId, Name = t.Name.ToStringUtf8() };
                            foreach (var member in t.MemberData)
                            {
                                var gems = new Dictionary<uint, uint>();
                                foreach (var g in member.GemSlots)
                                    if (g.GemItemid != 0) gems[g.GemSlotId] = g.GemItemid;
                                team.Members[member.MemberSlotId] = new TeamMember(member.InstId, gems);
                            }
                            state.Teams.Normal[t.TeamId] = team;
                        }
                        break;
                    }
                    case Cmd.ScResTaskList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Task_List.Parser.ParseFrom(pkt.Package.Body);
                        SeedTaskData(state, rsp.TaskData);
                        break;
                    }
                    case Cmd.ScTaskTrackDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Task_Track_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var tr in rsp.Tracked)
                            if (tr.Task != null && tr.Task.TaskId != 0)
                                state.Quests.Tracked[tr.WorldMapId] = new QuestKey(tr.Task.TaskType, tr.Task.TaskId);
                        break;
                    }
                    case Cmd.ScCaseData:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Case_Data.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var pc in rsp.ProcessingCase)
                        {
                            if (pc.CaseId > uint.MaxValue) continue;
                            var cp = new CaseProgress { Received = true };
                            if (pc.FinishedPhase != 0) cp.Completed.Add(pc.FinishedPhase);
                            foreach (var clue in pc.ClueStatus)
                            {
                                if (clue.ClueId > uint.MaxValue) continue;
                                var cid = (uint)clue.ClueId;
                                cp.GainTimes[cid] = clue.GainTime;
                                if (clue.OnSlot) cp.Slots[cid] = clue.NodeId;
                            }
                            state.Quests.Cases[(uint)pc.CaseId] = cp;
                        }
                        break;
                    }
                    case Cmd.ScCollectionGetList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Collection_Get_List.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var item in rsp.ItemList)
                            if (item.UniqId != 0 && item.Status >= EnmCollectionStatus.EcsCollected)
                                state.CollectedWorldObjects[item.UniqId] = (int)item.Status;
                        break;
                    }
                    case Cmd.ScUnlockDataGet:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Unlock_Data_Get.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var f in rsp.UnlockFeatureList)
                            state.UnlockedFeatures.Add(f.FeatureId);
                        break;
                    }
                    case Cmd.ScResRegionProgress:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Res_Region_Progress.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var r in rsp.RegionProgress)
                        {
                            foreach (var sr in r.SubRegionProgress)
                            {
                                state.UnlockedSubRegions.Add(sr.SubRegionId);
                                if (sr.ClaimedProgressValue.Count > 0)
                                    state.ClaimedRegionRewards[sr.SubRegionId] = [.. sr.ClaimedProgressValue];
                            }
                        }
                        break;
                    }
                    case Cmd.ScUrbanMemoryGetData:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Urban_Memory_Get_Data.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var um in rsp.UrbanMemoryList)
                            state.UrbanMemories[um.UrbanMemoryId] = new SavedUrbanMemory { Level = um.Level, Exp = um.Experience };
                        foreach (var obs in rsp.ObserveCollectionList)
                            if (obs.ObserveState == EnmObserveCollectibleState.EnmOcsFullyObserved)
                                state.ObservedCollections.Add(obs.ObserveCfgId);
                        break;
                    }
                    case Cmd.ScNewbieGetDataResponse:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Newbie_Get_Data_Response.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var s in rsp.Stages)
                            if (s.IsReward) state.ClaimedNewbieStages.Add(s.StageId);
                        foreach (var n in rsp.Newbies)
                        {
                            state.NewbieProgress[n.NewbieId] = n.Progress;
                            if (n.IsReward) state.ClaimedNewbieIds.Add(n.NewbieId);
                        }
                        break;
                    }
                    case Cmd.ScDungeonsFullData:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Dungeons_Full_Data.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.Data?.CommonData != null)
                            foreach (var d in rsp.Data.CommonData.DungeonsList)
                                state.DungeonPassCounts[d.Id] = d.Count;
                        if (rsp.Data?.GroupStateData != null)
                            foreach (var g in rsp.Data.GroupStateData.List)
                                if (g.State >= 2) state.UnlockedDungeonGroups.Add(g.DungeonsGroupId);
                        break;
                    }
                    case Cmd.ScAchievementQuery:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Achievement_Query.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.Data != null)
                        {
                            foreach (var a in rsp.Data.AchievementList)
                            {
                                state.AchievementProgress[a.AchievementId] = a.Progress;
                                if (a.IsRewarded) state.ClaimedAchievements.Add(a.AchievementId);
                            }
                            foreach (var g in rsp.Data.AchievementGroupList)
                                if (g.IsRewarded) state.ClaimedAchievementGroups.Add(g.AchievementGroupId);
                        }
                        break;
                    }
                    case Cmd.ScDailyMissionQuery:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Daily_Mission_Query.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.Data != null)
                        {
                            state.DailyActivePoint = rsp.Data.ActivePoint;
                            if (rsp.Data.MissionListData != null)
                                foreach (var m in rsp.Data.MissionListData.MissionItems)
                                {
                                    state.DailyMissionProgress[m.MissionId] = m.Progress;
                                    if (m.IsClaimed) state.ClaimedDailyMissions.Add(m.MissionId);
                                }
                            if (rsp.Data.RewardData != null)
                                state.ClaimedDailyRewardIds.UnionWith(rsp.Data.RewardData.ClaimedRewardids);
                        }
                        break;
                    }
                    case Cmd.ScResAffinityInfo:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Res_Affinity_Info.Parser.ParseFrom(pkt.Package.Body);
                        state.TotalRemainingDayGiftCnt = rsp.TotalRemainingDayGiftCnt;
                        state.DailyInviteRemainingCnt = rsp.DailyInviteRemainingCnt;
                        foreach (var a in rsp.AffinityList)
                        {
                            var saved = new SavedAffinityInfo
                            {
                                Level = Math.Max(1u, a.Level),
                                Exp = a.Exp,
                                AssistantPos = a.AssistantPos,
                                RemainingDayGiftCnt = a.RemainingDayGiftCnt,
                                RemainingExtraDayGiftCnt = a.RemainingExtraDayGiftCnt,
                                ClaimedRewardLevel = a.ClaimedRewardLevel,
                                TotalCompanionDays = Math.Max(1u, a.TotalCompanionDays),
                                TotalGiftCount = a.TotalGiftCount,
                                CoverPhotoId = a.CoverPhotoId
                            };
                            saved.UnlockedMemoirPhotos.UnionWith(a.UnlockedMemoirPhotos);
                            saved.CompletedDateTaskIds.UnionWith(a.CompletedDateTaskIds);
                            foreach (var loc in a.InviteLocationList)
                            {
                                saved.InviteLocationCounts[loc.LocationId] = loc.InviteCnt;
                                if (loc.ScenarioIds.Count > 0)
                                    saved.InviteScenarioIds[loc.LocationId] = [.. loc.ScenarioIds];
                            }
                            if (a.RedPointInfo != null)
                            {
                                saved.ReadStage = a.RedPointInfo.ReadStage;
                                saved.ReadIntelIds.UnionWith(a.RedPointInfo.ReadIntelIds);
                                saved.ReadVoiceIds.UnionWith(a.RedPointInfo.ReadVoiceIds);
                                saved.CompletedCoupleActionIds.UnionWith(a.RedPointInfo.CompletedCoupleActionIds);
                                saved.ReadMemoirPhotoIds.UnionWith(a.RedPointInfo.ReadMemoirPhotos);
                                saved.ReadMemoirEventIds.UnionWith(a.RedPointInfo.ReadMemoirEvents);
                            }
                            state.Affinities[a.CharUid] = saved;
                        }
                        break;
                    }
                    case Cmd.ScResAffinityMemoirEventList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Res_Affinity_Memoir_Event_List.Parser.ParseFrom(pkt.Package.Body);
                        state.MemoirEvents.Clear();
                        foreach (var ev in rsp.MemoirEvents)
                        {
                            state.MemoirEvents.Add(new SavedMemoirEvent
                            {
                                CharUid = ev.CharUid,
                                Id = ev.Id,
                                EventType = ev.EventType,
                                Param = ev.Param,
                                CreateTs = ev.CreateTs,
                                CompanionDays = ev.CompanionDays,
                                IsFavorite = ev.IsFavorite,
                                IsRead = ev.IsRead
                            });
                        }
                        break;
                    }
                    case Cmd.ScLetterAllRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Letter_All_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        state.LettersSeeded = true;
                        state.LetterPageOpened = rsp.HasOpenedPage;
                        foreach (var l in rsp.LetterDatas)
                        {
                            var saved = new SavedLetter
                            {
                                Id = l.Id,
                                State = (int)l.State,
                                RecvTime = l.RecvTime,
                                ReadTime = l.ReadTime,
                                ReplyTime = l.ReplyTime,
                                OptionId = l.OptionId,
                                IsRewarded = l.IsRewarded
                            };
                            foreach (var ci in l.CommitItems)
                                saved.CommitItems.Add(new SavedMailItem(ci.ItemId, ci.Count));
                            state.Letters[l.Id] = saved;
                        }
                        break;
                    }
                    case Cmd.ScIntelCenterInfoRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Intel_Center_Info_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        state.IntelLevel = Math.Max(1u, rsp.IntelLevel);
                        state.TotalIntelCoinEarned = rsp.TotalIntelCoinEarned;
                        break;
                    }
                    case Cmd.ScWorldSkillTreeDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_WorldSkillTree_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var tree in rsp.Trees)
                        {
                            if (!state.WorldSkillTrees.TryGetValue(tree.TreeType, out var map))
                                state.WorldSkillTrees[tree.TreeType] = map = [];
                            foreach (var node in tree.Nodes)
                                map[node.NodeId] = node.Level;
                        }
                        break;
                    }
                    case Cmd.ScBigMonthCardDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Big_Month_Card_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.Data != null)
                        {
                            state.BigMonthCard.Grade = (int)rsp.Data.Grade;
                            state.BigMonthCard.Level = rsp.Data.Level;
                            state.BigMonthCard.Exp = rsp.Data.Exp;
                            state.BigMonthCard.TotalDailyExp = rsp.Data.TotalDailyExp;
                            state.BigMonthCard.TotalWeeklyExp = rsp.Data.TotalWeeklyExp;
                            foreach (var r in rsp.Data.Rewards)
                            {
                                foreach (var slot in r.Slots)
                                {
                                    if (!slot.Claimed) continue;
                                    if (slot.RewardGrade == EnmBigMonthCardGrade.None)
                                        state.BigMonthCard.ClaimedFreeLevels.Add(r.Level);
                                    else if (slot.RewardGrade == EnmBigMonthCardGrade.Paid)
                                        state.BigMonthCard.ClaimedPaidLevels.Add(r.Level);
                                }
                            }
                            foreach (var ev in rsp.Data.Events)
                                if (ev.Claimed && ev.Cfg != null)
                                    state.BigMonthCard.ClaimedEventIds.Add(ev.Cfg.Id);
                        }
                        break;
                    }
                    case Cmd.ScResSetting:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Res_Setting.Parser.ParseFrom(pkt.Package.Body);
                        state.SettingVersion = rsp.Version;
                        foreach (var mod in rsp.Modules)
                        {
                            state.SettingModules[mod.ModuleType] = mod.SubVersion;
                            var vals = new Dictionary<uint, string>();
                            foreach (var s in mod.Settings) vals[s.Key] = s.Value.ToBase64();
                            state.SettingValues[mod.ModuleType] = vals;
                        }
                        foreach (var c in rsp.CustomSettings)
                            state.CustomSettings[c.Key] = new SavedCustomSetting(c.Value.ToBase64(), c.Version);
                        break;
                    }
                    case Cmd.ScRookieGuideInfosRes:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Rookie_Guide_Infos_Res.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var g in rsp.GuideInfos)
                            if (g.IsGuideComplete) state.CompletedRookieGuides.Add(g.GuideId);
                        foreach (var e in rsp.EventCompleteInfos)
                            state.RookieGuideEvents[e.GuideId] = [.. e.IndexCompleted];
                        break;
                    }
                    case Cmd.ScResGuideInfo:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Res_Guide_Info.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var g in rsp.GuideList)
                            if (g.State == EnmGuideState.Readed) state.ReadGuides.Add(g.GuideId);
                        break;
                    }
                    case Cmd.ScInteractstateAllDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_InteractState_All_Data_RSP.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var s in rsp.InteractStates)
                            state.InteractStates[s.InstId] = new SavedInteractState(s.Type, s.State);
                        break;
                    }
                    case Cmd.ScPlayerLevelRewardDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Player_Level_Reward_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var node in rsp.Nodes)
                            if (node.State == EnmPlayerLevelRewardState.Claimed)
                                state.ClaimedLevels.Add(node.Level);
                        break;
                    }
                    case Cmd.ScGetPoolInfoAck:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Get_Pool_Info.Parser.ParseFrom(pkt.Package.Body);
                        state.Characters.GuideDrawn = !rsp.IsFirstGacha;
                        state.Gacha.FirstMultiDone = !rsp.IsFirstMult;
                        foreach (var p in rsp.PoolInfo)
                        {
                            var ps = new SavedGachaPoolState
                            {
                                AccumulateDrawCount = p.AccumulateDrawCount,
                                SelfSelectClaimed = p.IsTakeSelfSelectReward
                            };
                            if (p.TakeRebateMaxDraws > 0)
                                ps.ClaimedRebates.Add(p.TakeRebateMaxDraws);
                            state.Gacha.Pools[p.PoolId] = ps;
                        }
                        break;
                    }
                    case Cmd.ScBlindboxActivityDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_BlindboxActivity_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.Result == 0 && rsp.Info != null && rsp.Info.ActivityId != 0)
                        {
                            var list = new List<SavedBlindboxRecord>();
                            foreach (var r in rsp.Info.DrawRecords)
                                list.Add(new SavedBlindboxRecord { DropId = r.DropId, DrawTime = r.DrawTime });
                            state.BlindboxDraws[rsp.Info.ActivityId] = list;
                        }
                        break;
                    }
                    case Cmd.ScSigninActivityData:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_SignIn_Activity_Data.Parser.ParseFrom(pkt.Package.Body);
                        if (rsp.ActivityData != null)
                        {
                            var actId = rsp.ActivityData.ActivityId;
                            uint maxDay = 1;
                            foreach (var sd in rsp.ActivityData.SigninDatas)
                            {
                                if (sd.IsSignedIn && sd.Day > maxDay) maxDay = sd.Day;
                                if (sd.HasClaimed)
                                {
                                    if (!state.ClaimedSignInDays.TryGetValue(actId, out var set))
                                        state.ClaimedSignInDays[actId] = set = [];
                                    set.Add(sd.Day);
                                }
                            }
                            if (maxDay > state.SignInTotalDays) state.SignInTotalDays = maxDay;
                        }
                        break;
                    }
                    case Cmd.ScMailGetList:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Mail_Get_List.Parser.ParseFrom(pkt.Package.Body);
                        foreach (var m in rsp.Mails)
                        {
                            var content = m.Contents.FirstOrDefault();
                            var sm = new SavedMail
                            {
                                MailId = m.MailId,
                                Important = m.Important,
                                Open = m.Open,
                                HasRcvAttach = m.HasRcvAttach,
                                Time = m.Time,
                                ExpireTime = m.ExpireTime,
                                Type = m.Type,
                                TemplateId = m.TemplateId,
                                Language = content?.Language.ToStringUtf8() ?? "zh_CN",
                                Title = content?.Title.ToStringUtf8() ?? "",
                                Sender = content?.From.ToStringUtf8() ?? "",
                                Content = content?.Content.ToStringUtf8() ?? ""
                            };
                            foreach (var item in m.Items)
                                sm.Items.Add(new SavedMailItem(item.ItemId, item.Count));
                            state.Mails.Add(sm);
                        }
                        break;
                    }
                    case Cmd.ScProfileFullDataRsp:
                    {
                        seen.Add(pkt.CmdId);
                        var rsp = SC_Profile_Full_Data_Rsp.Parser.ParseFrom(pkt.Package.Body);
                        state.Characters.UnlockedHeadIcons.UnionWith(rsp.UnlockedHeadIconList);
                        break;
                    }
                }
            }
            catch
            {
                // Best-effort snapshot parsing; continue extracting remaining systems.
            }
        }

        // Prevent starter-mail auto-seeding from altering mail counts relative to the snapshot.
        state.LastSignInDayNumber = (int)((clock.GetUtcNow().ToUnixTimeSeconds() + 28800) / 86400);

        if (!seen.Contains((uint)Cmd.ScGetPoolInfoAck) &&
            (state.Quests.Finished.Contains(new QuestKey(1, 11001)) ||
             state.Characters.Owned.Values.Any(static c => c.CharacterId == 1004) ||
             state.Gacha.Pools.Values.Any(static p => p.AccumulateDrawCount > 0)))
        {
            state.Characters.GuideDrawn = true;
        }

        foreach (var ch in state.Characters.Owned.Values)
        {
            if (catalog.Tables.TryGet<P_CharacterTable>(ch.CharacterId, out var cRow))
            {
                var awakenCount = cRow.AwakenItemId != 0
                    ? (uint)Math.Max(0L, inventory.GetValueOrDefault(cRow.AwakenItemId))
                    : 0u;
                var inferred = 1u + (uint)ch.Points.Count + awakenCount;
                if (inferred > state.Gacha.CharacterObtainCounts.GetValueOrDefault(ch.CharacterId))
                    state.Gacha.CharacterObtainCounts[ch.CharacterId] = inferred;
            }
        }

        // Seed account record matching the capture login tokens.
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var accountsCol = db.GetCollection<BsonDocument>("accounts");
        var effectiveChannelUid = channelUid ?? accountId;
        var effectiveHeiToken = heiToken ?? $"replay_hei_{roleId}";
        var effectiveChannelToken = channelToken ?? $"replay_ch_{roleId}";
        var accDoc = new BsonDocument
        {
            { "_id", accountId },
            { "channelUid", effectiveChannelUid },
            { "passportId", Math.Abs(roleId) + 100_000_000L },
            { "heiToken", effectiveHeiToken },
            { "channelToken", effectiveChannelToken },
            { "tokenExpireAtMs", nowMs + 30L * 86400 * 1000 },
            { "udid", udid ?? $"replay_udid_{roleId}" },
            { "channelName", channelName ?? "mobile" },
            { "platform", userPlatform ?? "windows_release" },
            { "isGuest", false },
            { "marketingSubscribed", false },
            { "banEndTime", 0L },
            { "createdAtMs", nowMs },
            { "updatedAtMs", nowMs }
        };
        accountsCol.ReplaceOne(new BsonDocument("_id", accountId), accDoc, new ReplaceOptions { IsUpsert = true });

        // Seed player document with exact recorded roleId and hydrated GameplayState.
        var itemsDoc = new BsonDocument();
        foreach (var (itemId, count) in inventory)
            if (count > 0)
                itemsDoc.Add(itemId.ToString(CultureInfo.InvariantCulture), count);

        var playersCol = db.GetCollection<BsonDocument>("players");
        var playerDoc = new BsonDocument
        {
            { "_id", roleId },
            { "account", accountId },
            { "revision", 1L },
            { "inventory", itemsDoc },
            { "name", roleName },
            { "secondName", secondName },
            { "gender", gender },
            { "map", checked((long)mapId) },
            { "worldMap", checked((long)worldMapId) },
            { "lastLoginDay", state.LastSignInDayNumber },
            { "updatedAtMs", nowMs },
            { "gameplay", SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(state, SilverPalace.Serialization.AotJson.Exact) }
        };
        playersCol.ReplaceOne(new BsonDocument("_id", roleId), playerDoc, new ReplaceOptions { IsUpsert = true });

        return new ReplaySeedSummary(
            Seeded: true,
            Reason: "已从官服登录及首次进图快照恢复状态",
            RoleId: roleId,
            AccountId: accountId,
            MapId: mapId,
            OwnedCharacters: state.Characters.Owned.Count,
            Motives: state.Motives.Owned.Count,
            Items: inventory.Count,
            ActiveQuests: state.Quests.Active.Count,
            FinishedQuests: state.Quests.Finished.Count,
            UnlockedSubRegions: state.UnlockedSubRegions.Count);
    }

    private static void SeedTaskData(GameplayState state, PlayerTaskData? taskData)
    {
        if (taskData == null) return;
        foreach (var finished in taskData.FinishedTasks)
            state.Quests.Finished.Add(new QuestKey(finished.TaskType, finished.TaskId));
        foreach (var cur in taskData.ProcessingTasks)
        {
            var key = new QuestKey(cur.TaskType, cur.TaskId);
            if (state.Quests.Active.Any(a => a.Key == key)) continue;
            var active = new QuestProgress
            {
                Key = key,
                Step = cur.CurrentStep?.StepId ?? 0,
                Activated = cur.IsActivated
            };
            if (cur.CurrentStep != null)
            {
                foreach (var action in cur.CurrentStep.Actions)
                    if (action.Progress > 0)
                        active.Actions[action.ActionId] = action.Progress;
            }
            foreach (var lv in cur.LocalVariables)
                active.Variables[lv.VarId] = lv.Value;
            state.Quests.Active.Add(active);
        }
    }

    private static ReplaySeedSummary Empty(string reason) =>
        new(false, reason, 0, "", 0, 0, 0, 0, 0, 0, 0);
}
