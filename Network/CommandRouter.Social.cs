using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Player;
using SilverPalace.Network.Handlers;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private void RegisterSocial()
    {
        // Role & Time
        Gameplay<CS_Rename_Role, SC_Rename_Role>(
            Cmd.CsRenameRole, Cmd.ScRenameRole, true,
            (ctx, req) =>
            {
                var name = req.NewName.ToStringUtf8();
                ctx.Transition = ctx.Player.Profile with { Name = name };
                return new SC_Rename_Role { NewName = req.NewName, NameCode = GameHandlers.NameCodeFor(ctx.Transition) };
            },
            (r, e) => new() { Result = e, NewName = r.NewName });
        Gameplay<CS_Rename_Second_Role, SC_Rename_Second_Role>(
            Cmd.CsRenameSecondRole, Cmd.ScRenameSecondRole, true,
            (_, req) => new() { NewName = req.NewName },
            (r, e) => new() { Result = e, NewName = r.NewName });
        Gameplay<CS_Report_Time, SC_Report_Time>(
            Cmd.CsReportTime, Cmd.ScReportTime, false,
            (_, req) => new() { Timestamp = req.Timestamp },
            (r, e) => new() { Result = e, Timestamp = r.Timestamp });
        Gameplay<CS_Query_Time, SC_Query_Time>(
            Cmd.CsQueryTime, Cmd.ScQueryTime, false,
            (_, _) => new() { Timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
            (_, e) => new() { Result = e });

        // Profile
        ProfileData BuildProfile(GameplayContext ctx)
        {
            var icons = ctx.State.Characters.UnlockedHeadIcons.Order().ToArray();
            var defaultIcon = _gameplay.Characters.DefaultHeadIconForGender(ctx.Player.Profile.Gender);
            var headIconId = ctx.State.Profile.HeadIconId != 0
                ? (int)ctx.State.Profile.HeadIconId
                : (icons.Contains(defaultIcon) ? defaultIcon : (icons.Length > 0 ? icons[0] : defaultIcon));
            return new ProfileData
            {
                Uid = (ulong)ctx.Player.Id,
                Name = ByteString.CopyFromUtf8(ctx.Player.Profile.Name),
                NameCode = GameHandlers.NameCodeFor(ctx.Player.Profile),
                Level = checked((int)ctx.State.TeamLevel),
                WorldLevel = checked((int)ctx.State.WorldLevel),
                HeadIconId = headIconId,
                HeadFrameId = (int)(ctx.State.Profile.HeadFrameId != 0 ? ctx.State.Profile.HeadFrameId : 22220001u),
                TitleId = (int)ctx.State.Profile.TitleId,
                DecorationId = (int)ctx.State.Profile.DecorationId,
                Introduction = ByteString.CopyFromUtf8(ctx.State.Profile.Introduction),
                Gender = (EnmGender)ctx.Player.Profile.Gender,
                CharacterUnlockCount = ctx.State.Characters.Owned.Count,
                MotiveUnlockCount = ctx.State.Motives.Owned.Count,
                IntelCenterLevel = (int)Math.Max(1u, ctx.State.IntelLevel),
                RealtyLevel = (int)Math.Max(1u, ctx.State.HouseSys.Level)
            };
        }

        Gameplay<CS_Profile_Full_Data_Req, SC_Profile_Full_Data_Rsp>(
            Cmd.CsProfileFullDataReq, Cmd.ScProfileFullDataRsp, false,
            (ctx, _) =>
            {
                var rsp = new SC_Profile_Full_Data_Rsp { ProfileData = BuildProfile(ctx) };
                rsp.UnlockedHeadIconList.Add(ctx.State.Characters.UnlockedHeadIcons.Order());
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Profile_Query_Req, SC_Profile_Query_Rsp>(
            Cmd.CsProfileQueryReq, Cmd.ScProfileQueryRsp, false,
            (ctx, req) =>
            {
                var rsp = new SC_Profile_Query_Rsp();
                var self = BuildProfile(ctx);
                foreach (var uid in req.UidList)
                    if (uid == (ulong)ctx.Player.Id)
                        rsp.QueryResultList.Add(new ProfileQueryResult { ProfileData = self });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Profile_Change_Head_Icon_Req, SC_Profile_Change_Head_Icon_Rsp>(
            Cmd.CsProfileChangeHeadIconReq, Cmd.ScProfileChangeHeadIconRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.HeadIconId = (uint)Math.Max(0, req.HeadIconId);
                return new SC_Profile_Change_Head_Icon_Rsp { HeadIconId = req.HeadIconId };
            },
            (r, e) => new() { Result = e, HeadIconId = r.HeadIconId });
        Gameplay<CS_Profile_Change_Head_Frame_Req, SC_Profile_Change_Head_Frame_Rsp>(
            Cmd.CsProfileChangeHeadFrameReq, Cmd.ScProfileChangeHeadFrameRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.HeadFrameId = (uint)Math.Max(0, req.HeadFrameId);
                return new SC_Profile_Change_Head_Frame_Rsp { HeadFrameId = req.HeadFrameId };
            },
            (r, e) => new() { Result = e, HeadFrameId = r.HeadFrameId });
        Gameplay<CS_Profile_Change_Title_Req, SC_Profile_Change_Title_Rsp>(
            Cmd.CsProfileChangeTitleReq, Cmd.ScProfileChangeTitleRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.TitleId = (uint)Math.Max(0, req.TitleId);
                return new SC_Profile_Change_Title_Rsp { TitleId = req.TitleId };
            },
            (r, e) => new() { Result = e, TitleId = r.TitleId });
        Gameplay<CS_Profile_Change_Decoration_Req, SC_Profile_Change_Decoration_Rsp>(
            Cmd.CsProfileChangeDecorationReq, Cmd.ScProfileChangeDecorationRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.DecorationId = (uint)Math.Max(0, req.DecorationId);
                return new SC_Profile_Change_Decoration_Rsp { DecorationId = req.DecorationId };
            },
            (r, e) => new() { Result = e, DecorationId = r.DecorationId });
        Gameplay<CS_Profile_Introduction_Req, SC_Profile_Introduction_Rsp>(
            Cmd.CsProfileIntroductionReq, Cmd.ScProfileIntroductionRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.Introduction = req.Introduction.ToStringUtf8();
                return new SC_Profile_Introduction_Rsp { Introduction = req.Introduction };
            },
            (r, e) => new() { Result = e, Introduction = r.Introduction });
        Gameplay<CS_Profile_Change_Display_Characters_Req, SC_Profile_Change_Display_Characters_Rsp>(
            Cmd.CsProfileChangeDisplayCharactersReq, Cmd.ScProfileChangeDisplayCharactersRsp, true,
            (ctx, req) =>
            {
                ctx.State.Profile.DisplayCharUids = req.DisplayCharacterIdList.ToList();
                var rsp = new SC_Profile_Change_Display_Characters_Rsp();
                foreach (var uid in ctx.State.Profile.DisplayCharUids)
                    if (ctx.State.Characters.Owned.TryGetValue(uid, out var ch))
                        rsp.DisplayCharacterList.Add(new DisplayCharacterBriefData
                        {
                            InstId = ch.InstId, CharacterId = ch.CharacterId, Level = (int)ch.Level
                        });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Profile_Query_Display_Characters_Req, SC_Profile_Query_Display_Characters_Rsp>(
            Cmd.CsProfileQueryDisplayCharactersReq, Cmd.ScProfileQueryDisplayCharactersRsp, false,
            (_, req) => new() { Uid = req.Uid },
            (r, e) => new() { Result = e, Uid = r.Uid });

        // Friends
        Gameplay<CS_Friend_List_Req, SC_Friend_List_Rsp>(
            Cmd.CsFriendListReq, Cmd.ScFriendListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Received_ApplyList_Req, SC_Friend_Received_ApplyList_Rsp>(
            Cmd.CsFriendReceivedApplyListReq, Cmd.ScFriendReceivedApplyListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Sent_ApplyList_Req, SC_Friend_Sent_ApplyList_Rsp>(
            Cmd.CsFriendSentApplyListReq, Cmd.ScFriendSentApplyListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Blacklist_Req, SC_Friend_Blacklist_Rsp>(
            Cmd.CsFriendBlacklistReq, Cmd.ScFriendBlacklistRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Search_Req, SC_Friend_Search_Rsp>(
            Cmd.CsFriendSearchReq, Cmd.ScFriendSearchRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Recommend_List_Req, SC_Friend_Recommend_List_Rsp>(
            Cmd.CsFriendRecommendListReq, Cmd.ScFriendRecommendListRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Apply_Req, SC_Friend_Apply_Rsp>(
            Cmd.CsFriendApplyReq, Cmd.ScFriendApplyRsp, false, (_, r) => new() { Uid = r.Uid }, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Friend_Handle_Apply_Req, SC_Friend_Handle_Apply_Rsp>(
            Cmd.CsFriendHandleApplyReq, Cmd.ScFriendHandleApplyRsp, false, (_, r) => new() { UidList = { r.UidList }, Accept = r.Accept }, (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Remove_Req, SC_Friend_Remove_Rsp>(
            Cmd.CsFriendRemoveReq, Cmd.ScFriendRemoveRsp, false, (_, r) => new() { Uid = r.Uid }, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Friend_Update_Remark_Name_Req, SC_Friend_Update_Remark_Name_Rsp>(
            Cmd.CsFriendUpdateRemarkNameReq, Cmd.ScFriendUpdateRemarkNameRsp, false, (_, r) => new() { Uid = r.Uid, RemarkName = r.RemarkName }, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Friend_Add_To_Blacklist_Req, SC_Friend_Add_To_Blacklist_Rsp>(
            Cmd.CsFriendAddToBlacklistReq, Cmd.ScFriendAddToBlacklistRsp, false, (_, r) => new() { Uid = r.Uid }, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Friend_Remove_From_Blacklist_Req, SC_Friend_Remove_From_Blacklist_Rsp>(
            Cmd.CsFriendRemoveFromBlacklistReq, Cmd.ScFriendRemoveFromBlacklistRsp, false, (_, r) => new() { Uid = r.Uid }, (r, e) => new() { Result = e, Uid = r.Uid });
        Gameplay<CS_Friend_Relation_Query_Req, SC_Friend_Relation_Query_Rsp>(
            Cmd.CsFriendRelationQueryReq, Cmd.ScFriendRelationQueryRsp, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Setting_List_Req, SC_Friend_Setting_List_Rsp>(
            Cmd.CsFriendSettingListReq, Cmd.ScFriendSettingListRsp, false,
            (ctx, _) =>
            {
                var rsp = new SC_Friend_Setting_List_Rsp();
                foreach (var (k, v) in ctx.State.FriendSettings.OrderBy(static x => x.Key))
                    rsp.SettingList.Add(new FriendSettingData { SettingType = (int)k, Value = (int)v });
                return rsp;
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Update_Setting_Req, SC_Friend_Update_Setting_Rsp>(
            Cmd.CsFriendUpdateSettingReq, Cmd.ScFriendUpdateSettingRsp, true,
            (ctx, req) =>
            {
                ctx.State.FriendSettings[(uint)req.SettingType] = (uint)req.Value;
                return new SC_Friend_Update_Setting_Rsp
                {
                    SettingData = new FriendSettingData { SettingType = req.SettingType, Value = req.Value }
                };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Setting_Get_Req, SC_Friend_Setting_Get_Rsp>(
            Cmd.CsFriendSettingGetReq, Cmd.ScFriendSettingGetRsp, false,
            (ctx, req) => new()
            {
                SettingData = new FriendSettingData
                {
                    SettingType = req.SettingType,
                    Value = (int)ctx.State.FriendSettings.GetValueOrDefault((uint)req.SettingType)
                }
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_PS_Friend_List_Req, SC_PS_Friend_List_Rsp>(
            Cmd.CsPsFriendListReq, Cmd.ScPsFriendListRsp, false, (_, r) => new() { Op = r.Op }, (_, e) => new() { Result = e });
        Gameplay<CS_PS_Friend_Blacklist_Req, SC_PS_Friend_Blacklist_Rsp>(
            Cmd.CsPsFriendBlacklistReq, Cmd.ScPsFriendBlacklistRsp, false, (_, r) => new() { Op = r.Op }, (_, e) => new() { Result = e });
        Gameplay<CS_Friend_Report_Social_Restrict_Req, SC_Friend_Report_Social_Restrict_Rsp>(
            Cmd.CsFriendReportSocialRestrictReq, Cmd.ScFriendReportSocialRestrictRsp, false,
            (_, r) => new() { PsCommunicationRestricted = r.PsCommunicationRestricted, SdkSocialRestricted = r.SdkSocialRestricted },
            (_, e) => new() { Result = e });

        // Chat
        Gameplay<CS_Chat_Get_Conv_List, SC_Chat_Get_Conv_List>(
            Cmd.CsChatGetConvList, Cmd.ScChatGetConvList, false,
            (ctx, _) =>
            {
                var rsp = new SC_Chat_Get_Conv_List();
                foreach (var (peer, msgs) in ctx.State.Chats)
                    rsp.Convs.Add(new ChatConvBrief
                    {
                        PeerRoleId = peer,
                        LastRecvSeq = (ulong)msgs.Count,
                        LastReadSeq = (ulong)msgs.Count,
                        LastMsgTime = msgs.LastOrDefault()?.Timestamp ?? 0u
                    });
                return rsp;
            },
            (_, _) => new());
        Gameplay<CS_Chat_Create_Conv, SC_Chat_Create_Conv>(
            Cmd.CsChatCreateConv, Cmd.ScChatCreateConv, true,
            (ctx, req) =>
            {
                ctx.State.Chats.TryAdd(req.PeerRoleId, []);
                return new SC_Chat_Create_Conv { Conv = new ChatConvBrief { PeerRoleId = req.PeerRoleId } };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Chat_Del_Conv, SC_Chat_Del_Conv>(
            Cmd.CsChatDelConv, Cmd.ScChatDelConv, true,
            (ctx, req) =>
            {
                ctx.State.Chats.Remove(req.PeerRoleId);
                return new SC_Chat_Del_Conv { PeerRoleId = req.PeerRoleId };
            },
            (r, e) => new() { Result = e, PeerRoleId = r.PeerRoleId });
        Gameplay<CS_Chat_Get_Msg_List, SC_Chat_Get_Msg_List>(
            Cmd.CsChatGetMsgList, Cmd.ScChatGetMsgList, false,
            (ctx, req) =>
            {
                var rsp = new SC_Chat_Get_Msg_List { PeerRoleId = req.PeerRoleId };
                if (ctx.State.Chats.TryGetValue(req.PeerRoleId, out var msgs))
                {
                    for (var i = 0; i < msgs.Count; i++)
                        rsp.Msgs.Add(new ChatMsg
                        {
                            Seq = (ulong)(i + 1),
                            SenderRoleId = msgs[i].SenderUid,
                            ReceiverRoleId = req.PeerRoleId,
                            Content = msgs[i].Content,
                            SendTime = msgs[i].Timestamp
                        });
                }
                return rsp;
            },
            (r, e) => new() { Result = e, PeerRoleId = r.PeerRoleId });
        Gameplay<CS_Chat_Send_Msg, SC_Chat_Send_Msg>(
            Cmd.CsChatSendMsg, Cmd.ScChatSendMsg, true,
            (ctx, req) =>
            {
                if (!ctx.State.Chats.TryGetValue(req.PeerRoleId, out var msgs))
                    ctx.State.Chats[req.PeerRoleId] = msgs = [];
                var ts = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                msgs.Add(new SavedChatMessage { SenderUid = (ulong)ctx.Player.Id, Content = req.Content, Timestamp = ts });
                return new SC_Chat_Send_Msg
                {
                    PeerRoleId = req.PeerRoleId,
                    Msg = new ChatMsg
                    {
                        Seq = (ulong)msgs.Count,
                        SenderRoleId = (ulong)ctx.Player.Id,
                        ReceiverRoleId = req.PeerRoleId,
                        MsgType = req.MsgType,
                        Content = req.Content,
                        EmojiId = req.EmojiId,
                        SendTime = ts
                    }
                };
            },
            (r, e) => new() { Result = e, PeerRoleId = r.PeerRoleId });
        Gameplay<CS_Chat_Clear_Unread, SC_Chat_Clear_Unread>(
            Cmd.CsChatClearUnread, Cmd.ScChatClearUnread, false,
            (_, req) => new() { PeerRoleId = req.PeerRoleId },
            (r, e) => new() { Result = e, PeerRoleId = r.PeerRoleId });

        // Notice, Redeem, Survey, Follow, TextMask, RoleSnapshot
        Gameplay<CS_Notice_List, SC_Notice_List>(
            Cmd.CsReqNoticeList, Cmd.ScResNoticeList, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Redeem_Req, SC_Redeem_Rsp>(
            Cmd.CsRedeemReq, Cmd.ScRedeemRsp, true,
            (ctx, req) =>
            {
                var code = req.Code.ToStringUtf8().Trim();
                if (string.IsNullOrEmpty(code) || !ctx.State.RedeemedCodes.Add(code))
                    return new SC_Redeem_Rsp { Result = (int)EnmTextCode.EnmTextParamNotValid };
                return new SC_Redeem_Rsp { Result = 0 };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Wj_Completion_Query_Req, SC_Wj_Completion_Query_Rsp>(
            Cmd.CsReqWjCompletionQuery, Cmd.ScResWjCompletionQuery, false, (_, _) => new(), (_, e) => new() { Result = e });
        Gameplay<CS_Follow_Reward_Req, SC_Follow_Reward_Rsp>(
            Cmd.CsFollowRewardReq, Cmd.ScFollowRewardRsp, false,
            (ctx, _) => new() { RewardIds = { ctx.State.ClaimedFollowRewards.Order() } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Follow_Reward_Claim_Req, SC_Follow_Reward_Claim_Rsp>(
            Cmd.CsFollowRewardClaimReq, Cmd.ScFollowRewardClaimRsp, true,
            (ctx, req) =>
            {
                foreach (var id in req.RewardIds) ctx.State.ClaimedFollowRewards.Add(id);
                return new SC_Follow_Reward_Claim_Rsp { RewardIds = { req.RewardIds } };
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Follow_Report_Req, SC_Follow_Report_Rsp>(
            Cmd.CsFollowReportReq, Cmd.ScFollowReportRsp, false,
            (_, req) => new() { FollowIds = { req.FollowIds } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Text_Mask_Query_Req, SC_Text_Mask_Query_Rsp>(
            Cmd.CsTextMaskQueryReq, Cmd.ScTextMaskQueryRsp, false,
            (ctx, _) => new() { Ids = { ctx.State.TextMasks } },
            (_, e) => new() { Result = e });
        Gameplay<CS_Text_Mask_Add_Req, SC_Text_Mask_Add_Rsp>(
            Cmd.CsTextMaskAddReq, Cmd.ScTextMaskAddRsp, true,
            (ctx, req) =>
            {
                foreach (var id in req.Ids)
                    if (!ctx.State.TextMasks.Contains(id))
                        ctx.State.TextMasks.Add(id);
                return new SC_Text_Mask_Add_Rsp();
            },
            (_, e) => new() { Result = e });
        Gameplay<CS_Role_Snapshot_Save_Req, SC_Role_Snapshot_Save_Rsp>(
            Cmd.CsRoleSnapshotSaveReq, Cmd.ScRoleSnapshotSaveRsp, false,
            (_, _) => new(), (_, e) => new() { Result = e });

        // One-way GM & World interactions
        OneWayGameplay<CSReqGM>(Cmd.CsReqGm, true, (ctx, req) =>
        {
            var cmd = req.Cmd.ToStringUtf8().Trim().ToLowerInvariant();
            if (cmd is "add_item" or "give" && req.Params.Count >= 2 &&
                uint.TryParse(req.Params[0].ToStringUtf8(), out var itemId) &&
                long.TryParse(req.Params[1].ToStringUtf8(), out var count) && count > 0)
            {
                _gameplay.Drops.GrantItem(ctx, itemId, count, EnmItemReason.EnmItemChangeShop);
            }
            else if (cmd is "level" or "set_level" && req.Params.Count >= 1 &&
                     uint.TryParse(req.Params[0].ToStringUtf8(), out var lv) && lv >= 1)
            {
                ctx.State.TeamLevel = Math.Min(lv, 90u);
            }
        });
        OneWayGameplay<CSNotifyGMText>(Cmd.CsNotifyGmText, true, (_, _) => { });
        OneWayGameplay<CS_NpcDialogue>(Cmd.CsNpcDialogue, false, (_, _) => { });
        OneWayGameplay<CS_EntityOperation>(Cmd.CsEntityOperation, false, (_, _) => { });
    }
}
