using System.Net;
using System.Net.Sockets;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Login;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;

internal static partial class NetworkChecks
{
    private static SilverGateway Gateway(ResourceCatalog resources, MongoPlayerStore store,
        PlayerDispatcher dispatcher, WorldSessions world, bool enableUdp = true)
    {
        var login = new LoginService(store, dispatcher, world, resources.Tables, TimeProvider.System);
        var characters = new CharacterService(resources.Tables);
        var motives = new MotiveService(resources.Tables, characters, TimeProvider.System);
        var quests = new QuestService(resources.Tables, TimeProvider.System, characters, motives);
        var gameplay = new GameplayService(store, resources.Tables, quests, characters,
            new TeamService(resources.Tables, characters));
        var handlers = new GameHandlers(login, new MapService(resources.Tables), gameplay,
            resources.Tables, TimeProvider.System);
        var battle = new BattleService(resources.Tables, characters, TimeProvider.System);
        return new SilverGateway(0, new CommandRouter(resources, login, handlers, gameplay, motives, battle),
            NullLogger<SilverGateway>.Instance, enableUdp: enableUdp);
    }

    public static async Task<ulong> Run(ResourceCatalog resources, MongoPlayerStore store)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var dispatcher = new PlayerDispatcher();
        var world = new WorldSessions(TimeProvider.System);
        using var gateway = Gateway(resources, store, dispatcher, world);
        await gateway.StartAsync(token);
        using var pending = new TcpClient();
        ulong role;
        try
        {
            using var first = await SilverConnection.ConnectAsync("127.0.0.1", gateway.Port, token);
            using var invalid = new TcpClient();
            await invalid.ConnectAsync(IPAddress.Loopback, gateway.Port, token);
            await invalid.GetStream().WriteAsync(new byte[] { 1, 255, 255, 255, 255 }, token);
            await ExpectClosed(invalid);

            using var earlyHeartbeat = new TcpClient();
            await earlyHeartbeat.ConnectAsync(IPAddress.Loopback, gateway.Port, token);
            await earlyHeartbeat.GetStream().WriteAsync(new byte[] { 6, 0, 0, 0, 28 }, token);
            await ExpectClosed(earlyHeartbeat);

            // A partial hello must not block the next handshake or hold up shutdown.
            await pending.ConnectAsync(IPAddress.Loopback, gateway.Port, token);
            await pending.GetStream().WriteAsync(new byte[] { 1, 0 }, token);
            using var second = await SilverConnection.ConnectAsync("127.0.0.1", gateway.Port, token);
            Check(first.ConnectionId != second.ConnectionId &&
                first.UdpPort == gateway.UdpPort && second.UdpPort == gateway.UdpPort && first.UdpPort > 0,
                "Expected distinct TCP sessions advertising the active UDP gate port");

            var ping = ByteString.CopyFrom(0, 255, 128, 1);
            var gatePing = ByteString.CopyFromUtf8("gate");
            var query = new CS_Pak_Key_Query { Version = ByteString.CopyFromUtf8(resources.Version) };
            var beforeHeartbeatMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await first.SendHeartbeatAsync(token);
            await first.SendAsync(Packet(1, ping), token);
            await first.SendHeartbeatAsync(token);
            await first.SendAsync(Packet(3, gatePing), token);
            await second.SendAsync(Packet(10031, query.ToByteString()), token);
            var answer = await second.ReceiveAsync(token);
            Check(answer.Head?.Cmd == 10032 && SC_Pak_Key_Ntf.Parser.ParseFrom(answer.Body)
                is { Result: 0, IsFinished: true, PakKeys.Count: 0 }, "Expected a final empty Pak notification");
            Check((await first.ReceiveAsync(token)).Equals(Packet(2, ping)), "Missing or altered pong");
            Check((await first.ReceiveAsync(token)).Equals(Packet(4, gatePing)), "Missing or altered gate pong");
            Check(first.LastServerTimeMs >= beforeHeartbeatMs - 1000 && first.LastServerRttUs == 0,
                "Missing or invalid heartbeat acknowledgement");

            await second.SendAsync(Packet(uint.MaxValue, ByteString.Empty), token);
            var rejected = await second.ReceiveAsync(token);
            Check(rejected.Head?.Cmd == 121 && SC_Forbidden_Cmd_Response.Parser.ParseFrom(rejected.Body)
                is { CmdId: uint.MaxValue, Result: not 0 }, "Unknown command was not rejected with its original ID");
            role = await CheckRoleFlow(first, second, resources, world, store, token);
        }
        finally
        {
            await gateway.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
        await ExpectClosed(pending);
        Check(world.Count == 0, "Network role was left online after shutdown");
        await CheckUdpChannel(resources, store, token);
        return role;
    }

    private static async Task CheckUdpChannel(ResourceCatalog resources, MongoPlayerStore store, CancellationToken token)
    {
        await using var dispatcher = new PlayerDispatcher();
        var world = new WorldSessions(TimeProvider.System);

        using (var tcpOnly = Gateway(resources, store, dispatcher, world, enableUdp: false))
        {
            await tcpOnly.StartAsync(token);
            try
            {
                using var disabledPeer = await SilverConnection.ConnectAsync("127.0.0.1", tcpOnly.Port, token);
                Check(tcpOnly.UdpPort == 0 && disabledPeer.UdpPort == 0,
                    "Expected UDP port 0 when UDP gateway is disabled");
            }
            finally
            {
                await tcpOnly.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
            }
        }

        using var gateway = Gateway(resources, store, dispatcher, world, enableUdp: true);
        await gateway.StartAsync(token);
        try
        {
            using var peer = await SilverConnection.ConnectAsync("127.0.0.1", gateway.Port, token);
            Check(gateway.UdpPort > 0 && peer.UdpPort == gateway.UdpPort,
                "UDP gateway did not advertise its bound UDP port");

            // Verify UDP heartbeat echo and server timestamp.
            const ulong clientSentMs = 1234567890UL;
            var beforeHbMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await peer.SendUdpHeartbeatAsync(clientSentMs, token);
            var ack = await peer.ReceiveUdpHeartbeatAckAsync(token);
            Check(ack.ClientSentMs == clientSentMs && ack.ServerTimeMs >= (ulong)Math.Max(0L, beforeHbMs - 1000),
                $"Invalid UDP heartbeat ack: sent={ack.ClientSentMs}, server={ack.ServerTimeMs}");

            var c = new Client(peer, token);
            var loginAcc = await c.Request(10001,
                new CS_Account_Login { Userid = ByteString.CopyFromUtf8("checks-udp") },
                10002, SC_Account_Login.Parser);
            Check(loginAcc.Result == 0, "UDP check account login failed");
            var created = await c.Request(10005,
                new CS_Create_Role { RoleName = ByteString.CopyFromUtf8("测UDP") },
                10006, SC_Create_Role.Parser);
            var roleId = created.BriefRole.RoleId;
            await c.Bind(roleId);

            await c.Enter(roleId, WorldMap);
            await c.Finish(roleId, WorldMap);

            // Send stale position, then real position, then replay the stale datagram.
            var staleDatagram = peer.BuildUdpDatagram(Packet(20002, new CS_LocationSync
            {
                Location = new Vector3Int { X = 111, Y = 222, Z = 333 },
                MapId = WorldMap,
                UsingMemberSlot = 1
            }.ToByteString()));
            await peer.SendRawUdpDatagramAsync(staleDatagram, token);

            var expectedLoc = new Vector3Int { X = 132368, Y = 31939, Z = 32430 };
            await peer.SendUdpAsync(Packet(20002, new CS_LocationSync
            {
                Location = expectedLoc,
                MapId = WorldMap,
                UsingMemberSlot = 1
            }.ToByteString()), token);

            // Exact replay must be rejected by the 64-packet anti-replay window.
            await peer.SendRawUdpDatagramAsync(staleDatagram, token);

            // Synchronize with a heartbeat ack so all earlier UDP datagrams have been processed.
            await peer.SendUdpHeartbeatAsync(clientSentMs + 1, token);
            var ack2 = await peer.ReceiveUdpHeartbeatAckAsync(token);
            Check(ack2.ClientSentMs == clientSentMs + 1, "Second UDP heartbeat ack mismatch");

            // Enter instance map and return to WorldMap with savepoint=0/teleport=0.
            const ulong instanceMap = 212001001001;
            var enterInst = await c.Request(10013, new CS_Enter_Map { RoleId = roleId, MapId = instanceMap },
                10014, SC_Enter_Map.Parser);
            Check(enterInst.Result == 0, $"Enter instance map failed: {enterInst.Result}");
            var instReady = await c.Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(expectedLoc.Equals(instReady.LastLogoutLocation),
                $"Instance map ready hint missing synced world position: {instReady}");
            await c.Finish(roleId, instanceMap);

            var returnEntry = await c.Request(10013, new CS_Enter_Map { RoleId = roleId, MapId = WorldMap },
                10014, SC_Enter_Map.Parser);
            Check(returnEntry.Result == 0, $"Return to world map failed: {returnEntry.Result}");
            var returnReady = await c.Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(returnReady.BornPosType == EnmBornPosType.EnmBornPosition &&
                expectedLoc.Equals(returnReady.LastLogoutLocation) &&
                returnReady.Rotation == null,
                $"World return did not restore UDP-synced position: {returnReady}");
            await c.Finish(roleId, WorldMap);

            // Verify logout flushes LastWorldLocation to MongoDB.
            var newLoc = new Vector3Int { X = 135000, Y = 32100, Z = 33000 };
            await peer.SendUdpAsync(Packet(20002, new CS_LocationSync
            {
                Location = newLoc,
                MapId = WorldMap,
                UsingMemberSlot = 1
            }.ToByteString()), token);
            await peer.SendUdpHeartbeatAsync(clientSentMs + 2, token);
            await peer.ReceiveUdpHeartbeatAckAsync(token);

            var logout = await c.Request(10011, new CS_Role_Logout { RoleId = roleId }, 10012, SC_Role_Logout.Parser);
            Check(logout.Result == 0, "UDP check logout failed");

            var (_, saved) = store.LoadGameplay(checked((long)roleId));
            Check(saved?.LastWorldLocation is { MapId: WorldMap } loc &&
                loc.Position.SequenceEqual([newLoc.X, newLoc.Y, newLoc.Z]),
                "Logout did not persist UDP-synced LastWorldLocation to MongoDB");
        }
        finally
        {
            await gateway.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private const ulong WorldMap = 101000000000;
    private static CS_Account_Login Account() => new() { Userid = ByteString.CopyFromUtf8("checks-角色") };

    internal sealed class Client(SilverConnection peer, CancellationToken token)
    {
        public List<SC_Unlock_Feature_Update_Ntf> FeatureUpdates { get; } = [];
        public List<SC_Unlock_Condition_Update_Ntf> ConditionUpdates { get; } = [];
        public List<SC_Award_Show_Ntf> AwardShows { get; } = [];
        public List<SC_Collection_Data_Ntf> CollectionUpdates { get; } = [];
        public List<SC_Unlock_Sub_Region_Ntf> SubRegionUnlocks { get; } = [];
        public List<SC_Sub_Region_Update_Ntf> SubRegionUpdates { get; } = [];
        public List<SC_Unlock_Teleport_Ntf> TeleportUnlocks { get; } = [];
        public List<SC_TmpCharacter_Add_Ntf> TrialAdds { get; } = [];
        public List<SC_TmpCharacter_Del_Ntf> TrialDeletes { get; } = [];
        public List<SC_Newbie_Progress_Update_Ntf> NewbieUpdates { get; } = [];
        public List<SC_Achievement_Complete_Notify> AchievementNotifications { get; } = [];
        public List<SC_Letter_Recv_Ntf> LetterNotifications { get; } = [];

        public async Task<T> Request<T>(uint id, IMessage request, uint reply, MessageParser<T> parser,
            Action<CSMsgPkg>? onPush = null)
            where T : IMessage<T>
        {
            await peer.SendAsync(Packet(id, request.ToByteString()), token);
            return await Read(reply, parser, onPush);
        }

        public async Task<T> Read<T>(uint id, MessageParser<T> parser, Action<CSMsgPkg>? onPush = null) where T : IMessage<T>
        {
            var packet = await peer.ReceiveAsync(token);
            while (packet.Head.Cmd != id)
            {
                if (onPush != null)
                    onPush(packet);
                else if (packet.Head.Cmd == 10912)
                    ConditionUpdates.Add(SC_Unlock_Condition_Update_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 10913)
                    FeatureUpdates.Add(SC_Unlock_Feature_Update_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 10217)
                    AwardShows.Add(SC_Award_Show_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 20104)
                    CollectionUpdates.Add(SC_Collection_Data_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 21204)
                    SubRegionUnlocks.Add(SC_Unlock_Sub_Region_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 21205)
                    SubRegionUpdates.Add(SC_Sub_Region_Update_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 20016)
                    TeleportUnlocks.Add(SC_Unlock_Teleport_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 23302)
                    TrialAdds.Add(SC_TmpCharacter_Add_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 23303)
                    TrialDeletes.Add(SC_TmpCharacter_Del_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 10852)
                    NewbieUpdates.Add(SC_Newbie_Progress_Update_Ntf.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 20454)
                    AchievementNotifications.Add(SC_Achievement_Complete_Notify.Parser.ParseFrom(packet.Body));
                else if (packet.Head.Cmd == 23002)
                    LetterNotifications.Add(SC_Letter_Recv_Ntf.Parser.ParseFrom(packet.Body));
                else
                    break;
                packet = await peer.ReceiveAsync(token);
            }
            Check(packet.Head.Cmd == id && packet.Head.Version == 1, $"Expected {id}, received {packet.Head.Cmd}");
            return parser.ParseFrom(packet.Body);
        }

        public Task<SC_Account_Login> Login() => Request(10001, Account(), 10002, SC_Account_Login.Parser);
        public Task<SC_Role_Login> Bind(ulong id) =>
            Request(10007, new CS_Role_Login { RoleId = id }, 10008, SC_Role_Login.Parser);
        public Task<SC_Fin_Enter_Map> Finish(ulong role, ulong map) =>
            Request(10015, new CS_Fin_Enter_Map { RoleId = role, MapId = map }, 10016, SC_Fin_Enter_Map.Parser);
        public async Task Enter(ulong role, ulong map, EnmBornPosType? expectedBorn = null)
        {
            var entered = await Request(10013, new CS_Enter_Map { RoleId = role, MapId = map },
                10014, SC_Enter_Map.Parser);
            Check(entered.Result == 0 && entered.MapId == map && entered.RoleId == role &&
                entered.MapInfo != null, $"Enter map {map} failed with {entered.Result}");
            var ready = await Read(10017, SC_Map_Ready_Ntf.Parser);
            Check(ready.MapId == map && ready.LastLogoutLocation == null &&
                (expectedBorn != null
                    ? ready.BornPosType == expectedBorn.Value
                    : ready.BornPosType is EnmBornPosType.EnmBornDefaultPos or EnmBornPosType.EnmBornSavePoint),
                $"Missing ready notification or incorrect spawn for {map}: {ready.BornPosType}");
        }
    }

    private static async Task<ulong> CheckRoleFlow(SilverConnection first, SilverConnection second,
        ResourceCatalog resources, WorldSessions world, MongoPlayerStore store, CancellationToken token)
    {
        var a = new Client(first, token);
        var b = new Client(second, token);
        Check((await a.Bind(9001)).Result == 114 && world.Count == 0, "Unauthenticated role login");
        var accounts = await Task.WhenAll(a.Login(), b.Login());
        Check(accounts.All(x => x.Result == 0 && x.BriefRole == null) &&
            accounts[0].ConnectIdentifyId == first.ConnectionId && accounts[1].ConnectIdentifyId == second.ConnectionId,
            "Account login created a role or mixed up connections");
        var create = new CS_Create_Role { RoleName = ByteString.CopyFromUtf8("初始") };
        var created = await Task.WhenAll(a.Request(10005, create, 10006, SC_Create_Role.Parser),
            b.Request(10005, create, 10006, SC_Create_Role.Parser));
        var id = created[0].BriefRole.RoleId;
        Check(id > 0 && created.All(x => x.Result == 0 && x.BriefRole.RoleId == id), "Duplicate role creation");
        Check((await a.Bind(id + 1)).Result != 0 && world.Count == 0, "Account claimed a foreign role");
        var login = await a.Bind(id);
        var start = resources.Tables.Get<S_PlayerIniTable>(1).DefaultMap;
        Check(login.Result == 0 && login.MapId == start && login.TodayFirstLogin && login.LoginId != 0 &&
            !login.IsInitedName && world.Count == 1, "Initial role login did not load player defaults");
        Check((await a.Finish(id, start)).Result != 0, "Finished without requesting entry");
        var badMap = await a.Request(10013, new CS_Enter_Map { RoleId = id, MapId = ulong.MaxValue },
            10014, SC_Enter_Map.Parser);
        Check(badMap.Result == 1501, "Unknown map was accepted");
        await a.Enter(id, start, EnmBornPosType.EnmBornDefaultPos);
        await a.Enter(id, start, EnmBornPosType.EnmBornDefaultPos);
        Check((await a.Finish(id, WorldMap)).Result != 0, "A different map completed the pending transition");
        var finish = await a.Finish(id, start);
        Check(finish.Result == 0 && finish.MapId == start && finish.RoleInfo.BaseInfo.RoleId == id &&
            finish.RoleInfo.MapInfo.CurrentWeather == resources.Tables.Get<S_PlayerIniTable>(1).Weather &&
            finish.RoleInfo.GlobalConf.MaxStamina > 0 && finish.TaskData != null, "Incomplete role snapshot");

        var init = new CS_Init_Role_Gender_And_Name
        {
            RoleName = ByteString.CopyFromUtf8("晨星"), SecondRoleName = ByteString.CopyFromUtf8("暮星"),
            Gender = EnmGender.Female, LanguageId = 1
        };
        var text = new CS_Check_Text
        {
            EventType = FenceEventType.EnmFenceEventName, Text = ByteString.CopyFromUtf8("名1234567")
        };
        var rejected = await a.Request(10022, text, 10023, SC_Check_Text.Parser);
        Check(rejected.Result == 1067 && rejected.Text == text.Text && rejected.EventType == text.EventType,
            "Name check failed to correlate an invalid name");
        text.Text = init.RoleName;
        Check((await a.Request(10022, text, 10023, SC_Check_Text.Parser)).Result == 0, "Valid name rejected");
        var named = await a.Request(10020, init, 10021, SC_Init_Role_Gender_And_Name.Parser);
        Check(named.RoleNameResult == 0 && named.RoleName == init.RoleName, "Name initialization failed");
        init.RoleName = ByteString.CopyFromUtf8("新名");
        var repeated = await a.Request(10020, init, 10021, SC_Init_Role_Gender_And_Name.Parser);
        Check(repeated is { GenderResult: 1049, RoleNameResult: 1044 } && repeated.RoleName == named.RoleName,
            "Name replay overwrote an initialized role");
        var bag = await a.Request(10210, new CS_Item_Bag_Get_List(), 10211, SC_Item_Bag_Get_List.Parser);
        Check(bag.Result == 0 && bag.Items.Any(x => x.ItemId == 22220001 && x.ItemNum == 1) &&
            bag.Items.All(x => x.ItemId != 1) && finish.RoleInfo.BaseInfo.Money.Any(m => m.Type == 1 && m.Amount == 2000),
            "Initial inventory and money are inconsistent");

        await CheckQuests(a, finish.TaskData!);
        await CheckQuestJourney(a, id, resources, store);
        await CheckQuestTime(a);
        await CheckOffers(a);
        await CheckCharacters(a, store, id, resources);
        await a.Enter(id, WorldMap);
        Check((await a.Finish(id, WorldMap)) is { Result: 0, WorldMapId: WorldMap }, "World map was not committed");
        await CheckTeams(a, store, id, resources);
        await CheckQuestBranch(a, id, resources, store);
        await CheckGuide(a, id, resources, store);
        await CheckMotives(a, id, resources, store);
        await CheckLockedLevelRewards(a, id, store);
        await CheckQuestShop(a, id, resources, store);
        await CheckLevelRewards(a, id, resources, store);
        await a.Enter(id, start); // Drop this transition before acknowledgement.
        var replacement = await b.Bind(id);
        Check(replacement.Result == 0 && replacement.MapId == WorldMap && !replacement.TodayFirstLogin &&
            replacement.IsInitedName && world.Count == 1, "Replacement loaded an unconfirmed map or lost the role");
        Check((await a.Finish(id, start)).Result == 117, "Stale connection overwrote the map");
        Check((await a.Request(10303, new CS_Task_ActionUpdate { TaskType = 1, ActionId = 999800100, Progress = 1 },
            10304, SC_Task_ActionUpdate.Parser)).Result == 117, "Stale connection advanced an action");
        await first.SendHeartbeatAsync(token);
        await first.SendAsync(Packet(1, ByteString.Empty), token);
        var kicked = await a.Read(10012, SC_Role_Logout.Parser);
        Check(kicked.Result == 117 && kicked.RoleId == id, "Stale heartbeat did not report takeover");
        first.Dispose();
        var info = await b.Request(10029, new CS_Account_Info_Query_Req(), 10030, SC_Account_Info_Query_Rsp.Parser);
        Check(info.Result == 0 && info.BaseInfo.RoleName == named.RoleName && world.Count == 1,
            "Old disconnect removed the replacement");
        return id;
    }

    public static async Task VerifyRestart(ResourceCatalog resources, MongoPlayerStore store, ulong role)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var world = new WorldSessions(TimeProvider.System);
        await using var dispatcher = new PlayerDispatcher();
        using var gateway = Gateway(resources, store, dispatcher, world);
        await gateway.StartAsync(timeout.Token);
        try
        {
            using var connection = await SilverConnection.ConnectAsync("127.0.0.1", gateway.Port, timeout.Token);
            var client = new Client(connection, timeout.Token);
            var account = await client.Login();
            Check(account.BriefRole?.RoleId == role && world.Count == 0, "Missing saved account or premature join");
            var login = await client.Bind(role);
            Check(login is { Result: 0, MapId: WorldMap, IsInitedName: true }, "Restart lost confirmed map or name");
            await client.Enter(role, WorldMap);
            var finish = await client.Finish(role, WorldMap);
            Check(finish.RoleInfo.BaseInfo.RoleName.ToStringUtf8() == "晨星", "Restart lost saved name");
            await VerifyQuests(client, finish);
            await VerifyCharacters(client);
            await VerifyTeams(client);
            await VerifyMotives(client);
            await VerifyLevelRewards(client);
            await CheckExploration(client, role, resources, store);
            await CheckNextChapter(client, role, resources, store);
            await CheckOfficialCaptureParity(resources, store, timeout.Token);
            var logout = await client.Request(10011, new CS_Role_Logout { RoleId = role }, 10012, SC_Role_Logout.Parser);
            Check(logout.Result == 0 && world.Count == 0, "Logout did not remove the role");
            var bag = await client.Request(10210, new CS_Item_Bag_Get_List(), 10211, SC_Item_Bag_Get_List.Parser);
            Check(bag.Result == 146 && bag.Items.Count == 0, "Logged-out session accessed the inventory");
            var resumed = await client.Bind(role);
            Check(resumed is { Result: 0, MapId: 100001001001, CurrentSavepoint: 12020016 },
                "Role login did not recover the last quest savepoint");
            var cases = await client.Request(10700, new CS_Case_Data(), 10701, SC_Case_Data.Parser);
            Check(cases.ProcessingCase.Any(c => c.CaseId == 1002 && c.FinishedPhase == 1002103) &&
                cases.ProcessingCase.Any(c => c.CaseId == 1003 && c.FinishedPhase == 1003103),
                "Re-login lost completed case phases");
            var effects = await client.Request(10600, new CS_Buff_Sync(), 10601, SC_Buff_Sync.Parser);
            Check(effects.Data.Count == 2, "Re-login lost the meal effects");
            await client.Request(10011, new CS_Role_Logout { RoleId = role }, 10012, SC_Role_Logout.Parser);
        }
        finally
        {
            await gateway.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static CSMsgPkg Packet(uint cmd, ByteString body) => new()
    {
#pragma warning disable CS0612 // SilverNet v1 includes the deprecated game_id on the wire.
        Head = new CSMsgHead { Version = 1, Cmd = cmd, GameId = 1 },
#pragma warning restore CS0612
        Body = body
    };

    private static async Task ExpectClosed(TcpClient client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            Check(await client.GetStream().ReadAsync(new byte[1], timeout.Token) == 0, "Expected connection close");
        }
        catch (IOException e) when (e.InnerException is SocketException
               { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }) { }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
