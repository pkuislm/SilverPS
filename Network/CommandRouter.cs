using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Login;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Http.Services;
using SilverPalace.Logging;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;
using Code = Pb.Network.EnmTextCode;

namespace SilverPalace.Network;

public sealed partial class CommandRouter
{
    private readonly LoginService _login;
    private readonly GameplayService _gameplay;
    private readonly ResourceCatalog _catalog;
    private readonly Dictionary<Cmd, Func<LoginSession, CSMsgPkg, Task<CSMsgPkg[]>>> _routes = new();

    public CommandRouter(ResourceCatalog catalog, LoginService login, GameHandlers game, GameplayService gameplay,
        MotiveService motives, BattleService battle, SdkProductCatalog? products = null,
        LocalPaymentOrderStore? orders = null, HotUpdateCatalog? hotUpdate = null)
    {
        _login = login;
        _catalog = catalog;
        _gameplay = gameplay;
        var productCatalog = products ?? new SdkProductCatalog(catalog.Tables);
        Require(Cmd.CsPing);
        Require(Cmd.ScPong);
        Require(Cmd.CsGatePing);
        Require(Cmd.ScGatePong);
        Require(Cmd.ScForbiddenCmdResponse, SC_Forbidden_Cmd_Response.Descriptor.FullName);
        Require(Cmd.ScMapReadyNtf, SC_Map_Ready_Ntf.Descriptor.FullName);
        Require(Cmd.ScNotifyUdpInfo, SC_UDP_Info_Ntf.Descriptor.FullName);
        RegisterLocationSync();

        var pakKeySource = hotUpdate ?? HotUpdateCatalog.Empty;
        Route<CS_Pak_Key_Query, SC_Pak_Key_Ntf>(Cmd.CsPakKeyQuery, Cmd.ScPakKeyNtf,
            (_, _, notifications) =>
            {
                const int chunkSize = 200;
                var keys = pakKeySource.PakKeys;
                if (keys.Count == 0)
                    return Task.FromResult(new SC_Pak_Key_Ntf { IsFinished = true, Result = 0 });

                SC_Pak_Key_Ntf BuildChunk(int offset)
                {
                    var count = Math.Min(chunkSize, keys.Count - offset);
                    var msg = new SC_Pak_Key_Ntf
                    {
                        IsFinished = offset + count >= keys.Count,
                        Result = 0
                    };
                    for (var i = 0; i < count; i++)
                    {
                        var item = keys[offset + i];
                        msg.PakKeys.Add(new PakKey
                        {
                            Id = item.Id,
                            Key = ByteString.CopyFromUtf8(item.KeyBase64)
                        });
                    }
                    return msg;
                }

                var first = BuildChunk(0);
                for (var offset = chunkSize; offset < keys.Count; offset += chunkSize)
                    notifications.Add((Cmd.ScPakKeyNtf, BuildChunk(offset)));
                return Task.FromResult(first);
            },
            (_, e) => new() { Result = e, IsFinished = true });
        Register<CS_Account_Login, SC_Account_Login>(Cmd.CsAccountLogin, Cmd.ScAccountLogin,
            game.AccountLogin, (_, e) => new() { Result = e });
        Register<CS_Create_Role, SC_Create_Role>(Cmd.CsCreateRole, Cmd.ScCreateRole,
            game.CreateRole, (_, e) => new() { Result = e });
        Register<CS_Role_Login, SC_Role_Login>(Cmd.CsRoleLogin, Cmd.ScRoleLogin,
            game.RoleLogin, (_, e) => new() { Result = e });
        Register<CS_Role_Logout, SC_Role_Logout>(Cmd.CsReqRoleLogout, Cmd.ScRoleLogout,
            game.RoleLogout, (r, e) => new() { Result = e, RoleId = r.RoleId });
        Route<CS_Enter_Map, SC_Enter_Map>(Cmd.CsEnterMap, Cmd.ScEnterMap,
            game.EnterMap, (r, e) => new() { Result = e, RoleId = r.RoleId, MapId = r.MapId });
        Route<CS_Fin_Enter_Map, SC_Fin_Enter_Map>(Cmd.CsFinEnterMap, Cmd.ScFinEnterMap,
            game.FinishMap, (r, e) => new() { Result = e, RoleId = r.RoleId, MapId = r.MapId });
        Register<CS_Account_Info_Query_Req, SC_Account_Info_Query_Rsp>(
            Cmd.CsAccountInfoQueryReq, Cmd.ScAccountInfoQueryRsp, game.AccountInfo, (_, e) => new() { Result = e });
        Register<CS_Schema_Info_Sync, SC_Schema_Info_Sync>(Cmd.CsSchemaInfoSync, Cmd.ScSchemaInfoSync,
            game.SchemaInfo, (_, e) => new() { Result = e });
        Register<CS_Check_Text, SC_Check_Text>(Cmd.CsCheckText, Cmd.ScCheckText, game.CheckText,
            (r, e) => new() { EventType = r.EventType, Text = r.Text, Result = e });
        Register<CS_Init_Role_Gender_And_Name, SC_Init_Role_Gender_And_Name>(
            Cmd.CsInitRoleGenderAndName, Cmd.ScInitRoleGenderAndName, game.InitName,
            (_, e) => new() { GenderResult = e, RoleNameResult = e, SecondRoleNameResult = e });
        Register<CS_Item_Bag_Get_List, SC_Item_Bag_Get_List>(Cmd.CsItemBagGetList, Cmd.ScItemBagGetList,
            game.Bag, (_, e) => new() { Result = e });
        RegisterQuests(gameplay.Quests);
        RegisterGuide(gameplay.Gacha);
        RegisterShop(gameplay.Quests);
        RegisterCases(gameplay.Quests);
        RegisterLevelRewards(gameplay.Quests);
        RegisterMotives(motives);
        RegisterCharacters(gameplay.Characters);
        RegisterTeams(gameplay.Teams);
        RegisterBattle(battle);
        RegisterHouse(gameplay.House);
        RegisterEquipment(gameplay.Equipment);
        RegisterWanted(gameplay.Wanted);
        RegisterBalatro(gameplay.Balatro);
        RegisterHorseRace(gameplay.HorseRace);
        RegisterCoffee(gameplay.Coffee);
        RegisterSubModes(gameplay.SubModes);
        RegisterSocial();
        RegisterProgression(gameplay.Progression);
        RegisterSystems(catalog.Tables, productCatalog, orders);

        void Register<TRequest, TResponse>(Cmd id, Cmd reply,
            Func<LoginSession, TRequest, Task<TResponse>> handle, Func<TRequest, int, TResponse> failure)
            where TRequest : IMessage<TRequest>, new()
            where TResponse : IMessage<TResponse>, new()
        {
            Route<TRequest, TResponse>(id, reply, (session, request, _) => handle(session, request), failure);
        }
    }

    private void OneWayGameplay<TRequest>(Cmd id, bool write, Action<GameplayContext, TRequest> handle)
        where TRequest : IMessage<TRequest>, new()
    {
        var descriptor = new TRequest().Descriptor;
        Require(id, descriptor.FullName);
        if (_catalog.Commands[(int)id].Pair != null)
            throw new InvalidDataException($"Expected unpaired command for {id}.");
        _routes.Add(id, async (session, packet) =>
        {
            var request = (TRequest)descriptor.Parser.ParseFrom(packet.Body);
            var preNotifications = new List<(Cmd Id, IMessage Body)>();
            var notifications = new List<(Cmd Id, IMessage Body)>();
            try
            {
                await _login.WithPlayer(session, player => _gameplay.Execute(player, write, context =>
                {
                    handle(context, request);
                    preNotifications.AddRange(context.PreNotifications);
                    notifications.AddRange(context.Notifications(_gameplay.Currencies));
                    return true;
                }));
            }
            catch (RuleViolation)
            {
                return [];
            }
            if (preNotifications.Count == 0 && notifications.Count == 0)
                return [];
            var replies = new CSMsgPkg[preNotifications.Count + notifications.Count];
            var index = 0;
            for (var i = 0; i < preNotifications.Count; i++)
            {
                var (cmd, body) = preNotifications[i];
                Require(cmd, body.Descriptor.FullName);
                replies[index++] = Reply(packet, cmd, body.ToByteString());
            }
            for (var i = 0; i < notifications.Count; i++)
            {
                var (cmd, body) = notifications[i];
                Require(cmd, body.Descriptor.FullName);
                replies[index++] = Reply(packet, cmd, body.ToByteString());
            }
            return replies;
        });
    }

    private void Gameplay<TRequest, TResponse>(Cmd id, Cmd reply, bool write,
        Func<GameplayContext, TRequest, TResponse> handle, Func<TRequest, int, TResponse> failure)
        where TRequest : IMessage<TRequest>, new()
        where TResponse : IMessage<TResponse>, new() =>
        Route<TRequest, TResponse>(id, reply, (session, request, preNotifications, notifications) =>
            _login.WithPlayer(session, player => _gameplay.Execute(player, write, context =>
            {
                var response = handle(context, request);
                preNotifications.AddRange(context.PreNotifications);
                notifications.AddRange(context.Notifications(_gameplay.Currencies));
                return response;
            })), failure);

    private void Route<TRequest, TResponse>(Cmd id, Cmd reply,
        Func<LoginSession, TRequest, List<(Cmd Id, IMessage Body)>, Task<TResponse>> handle,
        Func<TRequest, int, TResponse> failure)
        where TRequest : IMessage<TRequest>, new()
        where TResponse : IMessage<TResponse>, new() =>
        Route(id, reply, (session, request, _, notifications) => handle(session, request, notifications), failure);

    private void Route<TRequest, TResponse>(Cmd id, Cmd reply,
        Func<LoginSession, TRequest, List<(Cmd Id, IMessage Body)>, List<(Cmd Id, IMessage Body)>, Task<TResponse>> handle,
        Func<TRequest, int, TResponse> failure)
        where TRequest : IMessage<TRequest>, new()
        where TResponse : IMessage<TResponse>, new()
    {
        var descriptor = new TRequest().Descriptor;
        Require(id, descriptor.FullName);
        Require(reply, new TResponse().Descriptor.FullName);
        if (_catalog.Commands[(int)id].Pair is int pair && pair != (int)reply)
            throw new InvalidDataException($"Unexpected response mapping for {id}.");
        _routes.Add(id, async (session, packet) =>
        {
            var request = (TRequest)descriptor.Parser.ParseFrom(packet.Body);
            var preNotifications = new List<(Cmd Id, IMessage Body)>();
            var notifications = new List<(Cmd Id, IMessage Body)>();
            TResponse response;
            try { response = await handle(session, request, preNotifications, notifications); }
            catch (RuleViolation e)
            {
                return [Reply(packet, reply, failure(request, e.ProtocolCode ?? (int)Error(e)).ToByteString())];
            }
            var replies = new CSMsgPkg[preNotifications.Count + 1 + notifications.Count];
            var index = 0;
            for (var i = 0; i < preNotifications.Count; i++)
            {
                var (cmd, body) = preNotifications[i];
                Require(cmd, body.Descriptor.FullName);
                replies[index++] = Reply(packet, cmd, body.ToByteString());
            }
            replies[index++] = Reply(packet, reply, response.ToByteString());
            for (var i = 0; i < notifications.Count; i++)
            {
                var (cmd, body) = notifications[i];
                Require(cmd, body.Descriptor.FullName);
                replies[index++] = Reply(packet, cmd, body.ToByteString());
            }
            return replies;
        });
    }

    private void Require(Cmd id, string type = "")
    {
        if (!_catalog.Commands.TryGetValue((int)id, out var command) ||
            command.Type != type || command.Channel == "UDP")
            throw new InvalidDataException($"Unexpected TCP command mapping for {id}.");
    }

    private void RequireUdp(Cmd id, string type = "")
    {
        if (!_catalog.Commands.TryGetValue((int)id, out var command) ||
            command.Type != type || command.Channel != "UDP")
            throw new InvalidDataException($"Unexpected UDP command mapping for {id}.");
    }

    public bool IsUdpCommand(uint cmdId) =>
        cmdId == (uint)Cmd.ScNotifyUdpInfo ||
        (_catalog.Commands.TryGetValue((int)cmdId, out var command) && command.Channel == "UDP");

    private void RegisterLocationSync()
    {
        var descriptor = CS_LocationSync.Descriptor;
        RequireUdp(Cmd.CsLocationSync, descriptor.FullName);
        _routes.Add(Cmd.CsLocationSync, async (session, packet) =>
        {
            if (session.Player is null)
                return [];
            var request = (CS_LocationSync)descriptor.Parser.ParseFrom(packet.Body);
            if (request.Location is null)
                return [];
            if (!_catalog.Tables.TryGet<Pb.Resource.P_MapDataTable>(request.MapId, out var mapRow) ||
                mapRow.BClientOnly != 0)
                return [];
            try
            {
                await _login.WithPlayer(session, player =>
                {
                    player.RecordLocationSync(
                        request.MapId,
                        mapRow.WorldType,
                        request.Location.X,
                        request.Location.Y,
                        request.Location.Z,
                        request.UsingMemberSlot);
                    return true;
                });
            }
            catch (RuleViolation)
            {
                // Ignore stale or logging-out sessions for fire-and-forget UDP sync.
            }
            return [];
        });
    }

    public async Task FlushDisconnectAsync(LoginSession session)
    {
        if (session.Player is not { HasDirtyLiveSync: true })
            return;
        try
        {
            await _login.WithPlayer(session, player =>
            {
                _gameplay.FlushLiveSync(player);
                return true;
            });
        }
        catch (RuleViolation)
        {
            // Session was already taken over or logged out.
        }
    }

    public string CommandName(uint cmdId) =>
        _catalog.Commands.TryGetValue((int)cmdId, out var info) && !string.IsNullOrWhiteSpace(info.Name)
            ? info.Name
            : ((Cmd)cmdId).ToString();

    public LoginSession Open(ulong connectionId) => _login.Open(connectionId);

    public Task<CSMsgPkg[]> DispatchAsync(LoginSession session, CSMsgPkg request)
    {
        if (request.Head is not { Cmd: > 0 } head)
            throw new InvalidDataException("CSMsgPkg requires a nonzero command.");
        var id = (Cmd)head.Cmd;
        if (_routes.TryGetValue(id, out var route)) return route(session, request);
        if (id is Cmd.CsPing or Cmd.CsGatePing)
        {
            try { session.Touch(); }
            catch (RuleViolation e) when (e.Code == "stale_session")
            {
                var logout = new SC_Role_Logout { RoleId = (ulong)session.Player!.Id, Result = (int)Error(e) };
                session.Dispose();
                return Task.FromResult<CSMsgPkg[]>([Reply(request, Cmd.ScRoleLogout, logout.ToByteString())]);
            }
            var pong = id == Cmd.CsPing ? Cmd.ScPong : Cmd.ScGatePong;
            return Task.FromResult<CSMsgPkg[]>([Reply(request, pong, request.Body)]);
        }
        var knownName = _catalog.Commands.TryGetValue((int)head.Cmd, out var cmdInfo) ? cmdInfo.Name : null;
        SpLogger.ForbiddenPacket(head.Cmd, knownName, session.RoleId);
        var rejected = new SC_Forbidden_Cmd_Response
        {
            Result = (int)Code.EnmTextCmdForbiddenByServer, CmdId = head.Cmd
        };
        return Task.FromResult<CSMsgPkg[]>([Reply(request, Cmd.ScForbiddenCmdResponse, rejected.ToByteString())]);
    }

    private static CSMsgPkg Reply(CSMsgPkg request, Cmd id, ByteString body)
    {
        var head = request.Head.Clone();
        head.Cmd = (uint)id;
        return new CSMsgPkg { Head = head, Body = body };
    }

    private static Code Error(RuleViolation e) => e.Code switch
    {
        "no_account" => Code.EnmTextNotAccLogin,
        "empty_account" => Code.EnmTextAccLoginAccountEmpty,
        "repeat_login" => Code.EnmTextAccLoginRepeat,
        "missing_player" => Code.EnmTextNoPlayerData,
        "not_logged_in" => Code.EnmTextNotLogin,
        "stale_session" => Code.EnmTextAccLoginElsewhere,
        "busy" or "stopping" or "revision_conflict" => Code.EnmTextBusy,
        "insufficient_items" => Code.EnmTextItemNotEnough,
        "missing_map" => Code.EnmTextMapConfNotFound,
        "map_condition" => Code.EnmTextMapCondition,
        "locked_savepoint" => Code.EnmTextSavepointNotUnlocked,
        "locked_teleport" => Code.EnmTextTeleportNotUnlocked,
        "already_named" => Code.EnmTextRoleNameSetted,
        "invalid_name" => Code.EnmTextIllegalRoleName,
        "too_many_digits" => Code.EnmTextRoleNameTooManyDigits,
        "name_too_long" => Code.EnmTextRoleNameTooLong,
        "unsupported_text_event" => Code.EnmTextCheckEventTypeNotExist,
        "invalid_gender" => Code.EnmTextGenderParamWrong,
        "same_name" => Code.EnmTextRoleNameSame,
        "invalid_language" => Code.EnmTextInitNameLanguageInvalid,
        _ => Code.EnmTextParamNotValid
    };
}
