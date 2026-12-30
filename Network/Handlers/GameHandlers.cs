using System.Globalization;
using System.Text;
using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game;
using SilverPalace.Game.Login;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Http;
using SilverPalace.Resource;

namespace SilverPalace.Network.Handlers;

public sealed class GameHandlers(LoginService login, MapService maps, GameplayService gameplay,
    ITableManager tables, TimeProvider clock, IAccountStore? accounts = null, DispatchOptions? dispatch = null)
{
    public const uint ServerWorldId = 975;
    public const int DefaultTimeZoneOffsetSeconds = 28800;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static int NameCodeFor(RoleProfile role) =>
        role.Gender != 0 ? 100000 + (int)(Math.Abs(role.Id) % 900000L) : 0;

    public async Task<SC_Account_Login> AccountLogin(LoginSession session, CS_Account_Login request)
    {
        var heiToken = OptionalText(request.HeiToken);
        var channelToken = OptionalText(request.ChannelToken);
        var channelUid = OptionalText(request.ChannelUid);
        var udid = OptionalText(request.Udid);
        var userid = OptionalText(request.Userid);
        var channelName = OptionalText(request.ChannelName);
        var userPlatform = OptionalText(request.UserPlatform);

        if (accounts != null && (heiToken != null || channelToken != null || channelUid != null || userid != null))
        {
            AccountRecord? record;
            if (heiToken != null || channelToken != null)
            {
                record = await accounts.FetchOrCreateTokenSessionAsync(
                    new TokenSessionRequest(heiToken, channelToken, udid, channelName, null, userPlatform),
                    dispatch?.AutoCreateAccount ?? true);
                if (record is null)
                    return new SC_Account_Login { Result = (int)EnmTextCode.EnmTextAccLoginAccountDataFail };
            }
            else
            {
                record = await accounts.FindByIdentifierAsync(userid ?? channelUid!);
            }

            if (record is not null)
            {
                if (record.IsBanned(clock.GetUtcNow().ToUnixTimeSeconds()))
                {
                    return new SC_Account_Login
                    {
                        Result = (int)EnmTextCode.EnmTextAccLoginAccountBan,
                        Errormsg = ByteString.CopyFromUtf8(record.BanReason ?? "Account banned"),
                        BlackInfo = new BlackInfo { BanType = 1, EndTime = record.BanEndTime, ReasonId = 1 }
                    };
                }

                if (udid != null && !string.Equals(record.Udid, udid, StringComparison.Ordinal))
                    await accounts.UpdateRelationsAsync(record.SdkUid, heiToken, null, udid, null, userPlatform, channelName);

                var boundRole = await login.LoginAccountWithAliases(
                    session, record.SdkUid, [record.SdkUid, record.ChannelUid, channelUid, udid]);
                return new SC_Account_Login
                {
                    Userid = ByteString.CopyFromUtf8(record.SdkUid),
                    ConnectIdentifyId = session.ConnectionId,
                    WorldId = dispatch?.WorldId ?? ServerWorldId,
                    Timestamp = clock.GetUtcNow().ToUnixTimeSeconds(),
                    BriefRole = boundRole is long boundId ? new RoleListBriefInfo { RoleId = (ulong)boundId } : null,
                    NotifyId = ByteString.CopyFromUtf8(dispatch?.ServerName ?? "prod_official_cn"),
                    Env = ByteString.CopyFromUtf8(dispatch?.EnvName ?? "Pd-Release-CN")
                };
            }
        }

        // Local saves are identified by userid, falling back to channel_uid or udid for SDK logins.
        // Temporary passwords and SDK tokens are never stored.
        var identifier = !request.Userid.IsEmpty ? request.Userid
            : !request.ChannelUid.IsEmpty ? request.ChannelUid
            : request.Udid;
        var account = Text(identifier, (int)EnmSizeLimit.MaxUseridLen, "empty_account");
        var role = await login.LoginAccount(session, account);
        return new SC_Account_Login
        {
            Userid = ByteString.CopyFromUtf8(account), ConnectIdentifyId = session.ConnectionId,
            WorldId = dispatch?.WorldId ?? ServerWorldId, Timestamp = clock.GetUtcNow().ToUnixTimeSeconds(),
            BriefRole = role is long id ? new RoleListBriefInfo { RoleId = (ulong)id } : null,
            NotifyId = ByteString.CopyFromUtf8(dispatch?.ServerName ?? "prod_official_cn"),
            Env = ByteString.CopyFromUtf8(dispatch?.EnvName ?? "Pd-Release-CN")
        };
    }

    private static string? OptionalText(ByteString value)
    {
        if (value.IsEmpty) return null;
        try
        {
            var text = Utf8.GetString(value.Span).Trim();
            return string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public async Task<SC_Create_Role> CreateRole(LoginSession session, CS_Create_Role request)
    {
        // Creation uses provisional names. The player chooses both names later in the starting scene.
        var name = ProvisionalName(request.RoleName);
        var second = ProvisionalName(request.SecondRoleName);
        var id = await login.CreateRole(session, name, second);
        return new SC_Create_Role { BriefRole = new RoleListBriefInfo { RoleId = (ulong)id } };
    }

    public async Task<SC_Role_Login> RoleLogin(LoginSession session, CS_Role_Login request)
    {
        var (player, firstToday, savepoint) = await login.LoginRole(session, request.RoleId);
        return new SC_Role_Login
        {
            MapId = player.Profile.MapId, LoginId = player.LoginId, TodayFirstLogin = firstToday,
            IsInitedName = player.Profile.Gender != 0, CurrentSavepoint = savepoint,
            TimeZoneOffsetSeconds = DefaultTimeZoneOffsetSeconds
        };
    }

    public async Task<SC_Role_Logout> RoleLogout(LoginSession session, CS_Role_Logout request)
    {
        if (session.Player is { HasDirtyLiveSync: true })
        {
            try
            {
                await login.WithPlayer(session, player =>
                {
                    gameplay.FlushLiveSync(player);
                    return true;
                }, request.RoleId);
            }
            catch (RuleViolation)
            {
                // Let Logout surface any stale/invalid session error unchanged.
            }
        }
        await login.Logout(session, request.RoleId);
        return new SC_Role_Logout { RoleId = request.RoleId };
    }

    public Task<SC_Schema_Info_Sync> SchemaInfo(LoginSession session, CS_Schema_Info_Sync request) =>
        login.WithPlayer(session, p => new SC_Schema_Info_Sync { LoginId = p.LoginId });

    public Task<SC_Account_Info_Query_Rsp> AccountInfo(LoginSession session, CS_Account_Info_Query_Req request) =>
        login.WithPlayer(session, p => gameplay.Execute(p, false,
            ctx => new SC_Account_Info_Query_Rsp { BaseInfo = BaseInfo(ctx) }));

    public Task<SC_Check_Text> CheckText(LoginSession session, CS_Check_Text request) =>
        login.WithPlayer(session, _ =>
        {
            if (request.EventType != FenceEventType.EnmFenceEventName)
                throw new RuleViolation("unsupported_text_event");
            login.CheckName(Name(request.Text));
            return new SC_Check_Text { EventType = request.EventType, Text = request.Text };
        });

    public Task<SC_Init_Role_Gender_And_Name> InitName(LoginSession session, CS_Init_Role_Gender_And_Name request) =>
        login.WithPlayer(session, p =>
        {
            var initialized = p.Profile.Gender != 0;
            if (!initialized)
            {
                login.InitializeName(p, Name(request.RoleName), Name(request.SecondRoleName),
                    (int)request.Gender, request.LanguageId);
                gameplay.Execute(p, write: true,
                    ctx => gameplay.Characters.SyncProtagonistGender(ctx.State, p.Profile.Gender));
            }
            return new SC_Init_Role_Gender_And_Name
            {
                Gender = (EnmGender)p.Profile.Gender, RoleName = ByteString.CopyFromUtf8(p.Profile.Name),
                SecondRoleName = ByteString.CopyFromUtf8(p.Profile.SecondName),
                GenderResult = initialized ? (int)EnmTextCode.EnmTextGenderSetted : 0,
                RoleNameResult = initialized ? (int)EnmTextCode.EnmTextRoleNameSetted : 0,
                SecondRoleNameResult = initialized ? (int)EnmTextCode.EnmTextRoleNameSetted : 0,
                NameCode = NameCodeFor(p.Profile),
                NextRenameTime = 0
            };
        });

    private static string Name(ByteString value) => Text(value, (int)EnmSizeLimit.MaxNameLen, "invalid_name");

    private static string ProvisionalName(ByteString value)
    {
        if (value.IsEmpty) return "";
        var text = Text(value, (int)EnmSizeLimit.MaxUseridLen, "invalid_name");
        const int limit = (int)EnmSizeLimit.MaxNameLen;
        if (Utf8.GetByteCount(text) <= limit) return text;
        var builder = new StringBuilder(limit);
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (bytes + size > limit) break;
            builder.Append(rune.ToString());
            bytes += size;
        }
        return builder.ToString();
    }

    private static string Text(ByteString value, int limit, string error)
    {
        if (value.IsEmpty || value.Length > limit) throw new RuleViolation(error);
        string text;
        try { text = Utf8.GetString(value.Span); }
        catch (DecoderFallbackException) { throw new RuleViolation(error); }
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl)) throw new RuleViolation(error);
        return text;
    }

    public Task<SC_Enter_Map> EnterMap(LoginSession session, CS_Enter_Map request,
        List<(EClientServerCmds Id, IMessage Body)> notifications) =>
        login.WithPlayer(session, p => gameplay.Execute(p, false, ctx =>
        {
            var target = maps.Enter(ctx, request.MapId, (int)request.MapType, request.SavepointId, request.TeleportId);
            notifications.Add((EClientServerCmds.ScMapReadyNtf, new SC_Map_Ready_Ntf
            {
                MapId = target.Id, BornPosType = target.Born, LastLogoutLocation = target.Location,
                Rotation = target.Rotation, SavepointId = target.SavepointId, TeleportId = target.TeleportId,
                CurrentSavepoint = ctx.State.CurrentSavepoint, UnlockedSavepoints = { ctx.State.UnlockedSavepoints },
                UnlockedTeleportIdList = { ctx.State.UnlockedTeleports }
            }));
            return new SC_Enter_Map
            {
                RoleId = (ulong)p.Id, MapId = target.Id, MapInfo = MapInfo(ctx.State),
                SavepointId = target.SavepointId, TeleportId = target.TeleportId
            };
        }), request.RoleId);

    public Task<SC_Fin_Enter_Map> FinishMap(LoginSession session, CS_Fin_Enter_Map request,
        List<(EClientServerCmds Id, IMessage Body)> notifications) =>
        login.WithPlayer(session, p => gameplay.Execute(p, p.PendingMap != null, ctx =>
        {
            var previousMapId = p.CurrentMap?.Id ?? 0;
            var target = maps.Finish(ctx, request.MapId, (int)request.MapType);
            if (ctx.Transition != null)
            {
                gameplay.Quests.MapEntered(ctx);
                gameplay.Teams.SyncMapTrialTeam(ctx, previousMapId, target);
                gameplay.Regions.OnMapEntered(ctx, target);
            }
            notifications.AddRange(ctx.Notifications(gameplay.Currencies));
            return new SC_Fin_Enter_Map
            {
                RoleId = (ulong)p.Id, MapId = target.Id, WorldMapId = (ctx.Transition ?? p.Profile).WorldMapId,
                BornPosType = target.Born, LastLogoutLocation = target.Location, TaskData = gameplay.Quests.Snapshot(ctx),
                CurrentSavepoint = ctx.State.CurrentSavepoint, UnlockedSavepoints = { ctx.State.UnlockedSavepoints },
                UnlockedTeleportIdList = { ctx.State.UnlockedTeleports },
                RoleInfo = new RoleInfo
                {
                    BaseInfo = BaseInfo(ctx), MapInfo = MapInfo(ctx.State),
                    GlobalConf = new GlobalConf
                    {
                        SatietyLimit = GlobalValue(2), StaminaRegenMax = GlobalValue(3),
                        MaxStamina = GlobalValue(4), StaminaRegenInterval = GlobalValue(5),
                        MaxSilverCreatureCost = 100, MaxSilverCreatureNum = 50,
                        UnlockCollectionRange = 3500,
                        LaunchDate = ByteString.CopyFromUtf8("2025-04-24 16:14:00"),
                        MaxBagCell = 100, RewardExpireInterval = 300
                    }
                }
            };
        }), request.RoleId);

    public Task<SC_Item_Bag_Get_List> Bag(LoginSession session, CS_Item_Bag_Get_List request) =>
        login.WithPlayer(session, p => gameplay.Execute(p, false, ctx =>
        {
            var response = new SC_Item_Bag_Get_List();
            foreach (var (item, count) in ctx.View.Inventory)
                if (!gameplay.Currencies.ContainsKey(item))
                    response.Items.Add(new CmdItem { ItemId = item, ItemNum = checked((uint)count) });
            return response;
        }));

    private RoleBaseInfo BaseInfo(GameplayContext ctx)
    {
        var role = ctx.Player.Profile;
        var info = new RoleBaseInfo
        {
            RoleId = (ulong)role.Id, RoleName = ByteString.CopyFromUtf8(role.Name),
            SecondRoleName = ByteString.CopyFromUtf8(role.SecondName),
            Gender = (EnmGender)role.Gender, RoleNameInited = role.Gender != 0,
            NameCode = NameCodeFor(role),
            LevelData = ctx.State.Levels()
        };
        info.PlayerAttr.Add(new PlayerAttr
        {
            AttrType = (int)PlayerAttrType.EnmPlayerAttrSatiety,
            ValueUint32 = ctx.State.Satiety ?? tables.Get<S_PlayerIniTable>(1).Satiety
        });
        info.PlayerAttr.Add(new PlayerAttr
        {
            AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaCur,
            ValueUint32 = ctx.State.Stamina ?? checked((uint)GlobalValue(3))
        });
        info.PlayerAttr.Add(new PlayerAttr
        {
            AttrType = (int)PlayerAttrType.EnmPlayerAttrStaminaFulltime,
            ValueInt64 = ctx.State.StaminaFullTime
        });
        foreach (var (item, type) in gameplay.Currencies)
            if (ctx.Count(item) > 0) info.Money.Add(new PlayerMoney { Type = type, Amount = ctx.Count(item) });
        return info;
    }

    private static RoleMapInfo MapInfo(GameplayState state) =>
        new() { CurrentGametime = state.GameMinutes, CurrentWeather = state.Weather };

    private int GlobalValue(uint id) => checked((int)decimal.Parse(
        tables.Get<P_ServerGlobalConfig>(id).Value.ToStringUtf8(), CultureInfo.InvariantCulture));
}
