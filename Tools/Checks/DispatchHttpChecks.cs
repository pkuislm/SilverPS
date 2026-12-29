using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Pb.Network;
using SilverPalace.Database;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Login;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Http;
using SilverPalace.Http.Services;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;

internal static class DispatchHttpChecks
{
    public static async Task Run(ResourceCatalog resources, IMongoDatabase db, string snapshotDir, string tempDir)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;

        var playerStore = new MongoPlayerStore(db, resources.ContentHash);
        var accountStore = new MongoAccountStore(db, TimeProvider.System);
        var productCatalog = new SdkProductCatalog(resources.Tables);
        var paymentOrders = new LocalPaymentOrderStore(db, TimeProvider.System);
        var hotUpdateCacheDir = Path.Combine(tempDir, "hotupdate");
        var dispatchOptions = new DispatchOptions
        {
            Enabled = true,
            AutoCreateAccount = true,
            ServerId = 669,
            WorldId = 975,
            ServerName = "prod_official_cn",
            DisplayServerName = "官方服",
            LysKeyFile = Path.Combine(tempDir, "lys-test-key.pem"),
            HotUpdateProxyEnabled = true,
            OfficialHotUpdateUrl = "https://mock-hotupdate.example.test",
            HotUpdateCacheTtlSeconds = 300,
            HotUpdateCacheDirectory = hotUpdateCacheDir,
            OfficialHotUpdateHeiToken = "official-valid-hei-token",
            OfficialHotUpdateChannelToken = "official-valid-channel-token"
        };
        using var keyRing = new LysKeyRing(dispatchOptions);
        var issuer = new IdentityTokenIssuer(keyRing, TimeProvider.System);

        await using var dispatcher = new PlayerDispatcher();
        var world = new WorldSessions(TimeProvider.System);
        var login = new LoginService(playerStore, dispatcher, world, resources.Tables, TimeProvider.System);
        var characters = new CharacterService(resources.Tables);
        var motives = new MotiveService(resources.Tables, characters, TimeProvider.System);
        var quests = new QuestService(resources.Tables, TimeProvider.System, characters, motives);
        var gameplay = new GameplayService(playerStore, resources.Tables, quests, characters,
            new TeamService(resources.Tables, characters));
        var handlers = new GameHandlers(login, new MapService(resources.Tables), gameplay,
            resources.Tables, TimeProvider.System, accountStore, dispatchOptions);
        var battle = new BattleService(resources.Tables, characters, TimeProvider.System);
        var hotUpdate = HotUpdateCatalog.LoadOrEmpty(snapshotDir);
        using var mockHotUpdateHandler = new MockHotUpdateHandler(hotUpdate);
        using var hotUpdateService = new HotUpdateManifestService(
            dispatchOptions,
            hotUpdate,
            TimeProvider.System,
            NullLogger<HotUpdateManifestService>.Instance,
            mockHotUpdateHandler);
        var router = new CommandRouter(resources, login, handlers, gameplay, motives, battle,
            productCatalog, paymentOrders, hotUpdate);
        using var gateway = new SilverGateway(0, router, NullLogger<SilverGateway>.Instance);
        await gateway.StartAsync(ct);
        dispatchOptions.SilverPort = gateway.Port;

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions());
        SilverPalace.Serialization.AotJson.ConfigureHttp(builder.Services);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(resources);
        builder.Services.AddSingleton(hotUpdate);
        builder.Services.AddSingleton(hotUpdateService);
        builder.Services.AddSingleton(resources.Tables);
        builder.Services.AddSingleton<ITableManager>(resources.Tables);
        builder.Services.AddSingleton(dispatchOptions);
        builder.Services.AddSingleton(productCatalog);
        builder.Services.AddSingleton(paymentOrders);
        builder.Services.AddSingleton<IPlayerStore>(playerStore);
        builder.Services.AddSingleton<IRoleStore>(playerStore);
        builder.Services.AddSingleton<IGameplayStore>(playerStore);
        builder.Services.AddSingleton<IAccountStore>(accountStore);
        builder.Services.AddSingleton(keyRing);
        builder.Services.AddSingleton(issuer);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(world);
        builder.Services.AddSingleton(dispatcher);
        builder.Services.AddSingleton<PlayerService>();

        await using var app = builder.Build();
        app.MapDevelopmentApi(resources);
        app.MapDispatchRoutes();
        await app.StartAsync(ct);

        var address = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(15) };

        try
        {
            // 1. /dev middleware requires X-Palace-Dev: 1 on POST, while game routes do not.
            using (var forbidden = await http.PostAsJsonAsync("/dev/accounts", new { phone = "18900001111" }, ct))
                Assert(forbidden.StatusCode == HttpStatusCode.Forbidden,
                    $"Expected 403 without X-Palace-Dev, got {(int)forbidden.StatusCode}");

            // 2. fetchCurrentToken over encrypted Lys (unsigned UE client mode)
            var tokenJson = await PostLysAsync(http, keyRing, "/v3/api/v3/fetchCurrentToken",
                LysCryptoConstants.AccountService,
                new
                {
                    platform = "windows_release",
                    channelName = "mobile",
                    subChannelName = "onekey",
                    appId = "silver",
                    udid = "test-device-udid-001",
                    serverNode = "CN"
                },
                includeSignature: false,
                ct);
            using var tokenDoc = JsonDocument.Parse(tokenJson);
            var tr = tokenDoc.RootElement;
            Assert(tr.GetProperty("loginStatus").GetString() == "LOGIN_SUCCESS", "fetchCurrentToken status");
            var sdkUid = tr.GetProperty("sdkUid").GetString()!;
            var channelUid = tr.GetProperty("channelUid").GetString()!;
            var heiToken = tr.GetProperty("heiToken").GetString()!;
            var channelToken = tr.GetProperty("channelToken").GetString()!;
            var passportId = tr.GetProperty("passportId").GetInt64();
            Assert(sdkUid.Length == 26 && channelUid.Length == 32 && tr.GetProperty("serverId").GetString() == "975",
                "fetchCurrentToken identifiers");

            // 2b. SMS login flow matching 2.chlsj (safeCode -> safeLogin -> historicalSafeLogin -> /collect)
            var safeCodeJson = await PostLysAsync(http, keyRing, "/v3/api/v3/safeCode",
                LysCryptoConstants.AccountService,
                new
                {
                    platform = "windows_release",
                    channelName = "mobile",
                    appId = "silver",
                    phone = "13012345678",
                    clientIp = "192.168.2.4",
                    source = "login",
                    udid = "test-device-udid-001"
                },
                includeSignature: false,
                ct);
            using (var scDoc = JsonDocument.Parse(safeCodeJson))
            {
                Assert(scDoc.RootElement.GetProperty("coolDownSeconds").GetInt32() == 60, "safeCode coolDownSeconds");
                Assert(scDoc.RootElement.GetProperty("codeLength").GetInt32() == 0, "safeCode codeLength");
            }

            var safeLoginJson = await PostLysAsync(http, keyRing, "/v3/api/v3/safeLogin",
                LysCryptoConstants.AccountService,
                new
                {
                    platform = "windows_release",
                    channelName = "mobile",
                    subChannelName = "onekey",
                    appId = "silver",
                    udid = "test-device-udid-001",
                    serverNode = "CN",
                    channelUid = "",
                    channelToken = "",
                    deviceModel = "GenuineIntel|Test",
                    deviceBrand = "Windows",
                    phone = "86-13012345678",
                    code = "1122"
                },
                includeSignature: false,
                ct);
            string phoneSdkUid;
            using (var slDoc = JsonDocument.Parse(safeLoginJson))
            {
                var sl = slDoc.RootElement;
                Assert(sl.GetProperty("loginStatus").GetString() == "LOGIN_SUCCESS", "safeLogin status");
                Assert(sl.GetProperty("unionid").GetString() == "86-13012345678", "safeLogin unionid");
                phoneSdkUid = sl.GetProperty("sdkUid").GetString()!;
                Assert(phoneSdkUid.Length == 26 &&
                       !string.IsNullOrEmpty(sl.GetProperty("heiToken").GetString()) &&
                       !string.IsNullOrEmpty(sl.GetProperty("channelToken").GetString()),
                    "safeLogin identifiers");
            }

            var histLoginJson = await PostLysAsync(http, keyRing, "/v3/api/v3/historicalSafeLogin",
                LysCryptoConstants.AccountService,
                new
                {
                    platform = "windows_release",
                    channelName = "mobile",
                    subChannelName = "onekey",
                    appId = "silver",
                    udid = "test-device-udid-001",
                    serverNode = "CN",
                    phone = "86-13012345678",
                    code = "1122"
                },
                includeSignature: false,
                ct);
            using (var hlDoc = JsonDocument.Parse(histLoginJson))
            {
                Assert(hlDoc.RootElement.GetProperty("loginStatus").GetString() == "LOGIN_SUCCESS",
                    "historicalSafeLogin status");
                Assert(hlDoc.RootElement.GetProperty("sdkUid").GetString() == phoneSdkUid,
                    "historicalSafeLogin sdkUid mismatch");
            }

            using (var collectReq = new HttpRequestMessage(HttpMethod.Post, "/collect"))
            {
                collectReq.Headers.TryAddWithoutValidation("gz", "on");
                collectReq.Headers.TryAddWithoutValidation("enc", "on");
                collectReq.Content = new ByteArrayContent([0x00, 0x01, 0x02, 0x03]);
                collectReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var collect204 = await http.SendAsync(collectReq, ct);
                Assert(collect204.StatusCode == HttpStatusCode.NoContent, "collect octet-stream 204");
            }

            // 3. passport/role/query before role creation returns empty list (signed launcher mode)
            var emptyRolesJson = await PostLysAsync(http, keyRing, "/v3/api/v3/passport/role/query",
                LysCryptoConstants.AccountService,
                new { roleQueryScope = "AUTO_ASSOCIATED", channelToken, heiToken },
                includeSignature: true,
                ct);
            using (var emptyDoc = JsonDocument.Parse(emptyRolesJson))
                Assert(emptyDoc.RootElement.GetProperty("list").GetArrayLength() == 0, "expected empty role list");

            // 4. passport/identity-token/issue returns verifiable ES256 JWT
            var idTokenJson = await PostLysAsync(http, keyRing, "/v3/api/v3/passport/identity-token/issue",
                LysCryptoConstants.AccountService,
                new { channelToken, heiToken, udid = "test-device-udid-001", channelName = "mobile" },
                includeSignature: false,
                ct);
            using var idDoc = JsonDocument.Parse(idTokenJson);
            var jwt = idDoc.RootElement.GetProperty("identityToken").GetString()!;
            Assert(idDoc.RootElement.GetProperty("expireDuration").GetInt32() == 86400, "expireDuration");
            Assert(issuer.Verify(jwt, out var claims) && claims is not null, "ES256 JWT verification failed");
            using (claims)
            {
                Assert(claims!.RootElement.GetProperty("sub").GetString() == sdkUid, "JWT sub mismatch");
                Assert(claims.RootElement.GetProperty("passportId").GetInt64() == passportId, "JWT passportId mismatch");
                Assert(claims.RootElement.GetProperty("appId").GetString() == "silver", "JWT appId mismatch");
            }

            // 5. /v3/api/passport/relations with AES-192-CBC form data persists nickname
            var relPayload = JsonSerializer.Serialize(new
            {
                sdkUid,
                appId = "silver",
                platform = "windows_release",
                serverNode = "CN",
                gameUserId = sdkUid,
                loginChannel = "mobile",
                nickname = "TestDetective",
                channelUid,
                udid = "test-device-udid-001",
                heiToken
            });
            var relCipher = HeSdkCipher.EncryptData(relPayload, gzip: false);
            using (var relContent = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", relCipher)]))
            using (var relRsp = await http.PostAsync("/v3/api/passport/relations", relContent, ct))
            {
                relRsp.EnsureSuccessStatusCode();
                var body = await relRsp.Content.ReadAsStringAsync(ct);
                Assert(body.Contains("\"ret\":\"success\"", StringComparison.Ordinal), $"relations failed: {body}");
            }
            var reloadedAcc = await accountStore.FindByIdentifierAsync(sdkUid);
            Assert(reloadedAcc?.Nickname == "TestDetective", "relations did not persist nickname");

            // 6. GET /1.0/Release/server_info points to live SilverGateway
            var serverInfoUrl =
                $"/1.0/Release/server_info?app_id=silver&channel_name=mobile&hei_token={Uri.EscapeDataString(heiToken)}" +
                $"&channel_token={Uri.EscapeDataString(channelToken)}&sTag=Release&sBranch=1.0&version=1.0.0.41&auth_ver=V3";
            using var siDoc = JsonDocument.Parse(await http.GetStringAsync(serverInfoUrl, ct));
            Assert(siDoc.RootElement.GetProperty("Code").GetInt32() == 200, "server_info Code != 200");
            var firstServer = siDoc.RootElement.GetProperty("server_info")[0];
            Assert(firstServer.GetProperty("world_id").GetUInt32() == 975, "server_info world_id");
            var gatePort = firstServer.GetProperty("addr").GetProperty("port").GetInt32();
            Assert(gatePort == gateway.Port, "server_info port mismatch");

            // 7. SilverNet TCP login with HTTP-issued tokens -> create role -> init name -> charge goods list
            ulong roleId;
            using (var conn = await SilverConnection.ConnectAsync("127.0.0.1", gatePort, ct))
            {
                var client = new NetworkChecks.Client(conn, ct);
                var loginRsp = await client.Request(10001, new CS_Account_Login
                {
                    HeiToken = ByteString.CopyFromUtf8(heiToken),
                    ChannelToken = ByteString.CopyFromUtf8(channelToken),
                    ChannelUid = ByteString.CopyFromUtf8(channelUid),
                    Udid = ByteString.CopyFromUtf8("test-device-udid-001"),
                    ChannelName = ByteString.CopyFromUtf8("mobile"),
                    UserPlatform = ByteString.CopyFromUtf8("windows_release")
                }, 10002, SC_Account_Login.Parser);
                Assert(loginRsp.Result == 0 && loginRsp.Userid.ToStringUtf8() == sdkUid &&
                       loginRsp.NotifyId.ToStringUtf8() == "prod_official_cn",
                    $"TCP SDK login mismatch: {loginRsp}");

                var created = await client.Request(10005, new CS_Create_Role
                {
                    RoleName = ByteString.CopyFromUtf8("temp"),
                    SecondRoleName = ByteString.CopyFromUtf8("temp2")
                }, 10006, SC_Create_Role.Parser);
                roleId = created.BriefRole.RoleId;
                await client.Bind(roleId);
                await client.Enter(roleId, 205001001001);
                await client.Finish(roleId, 205001001001);

                var named = await client.Request(10020, new CS_Init_Role_Gender_And_Name
                {
                    Gender = EnmGender.Male,
                    RoleName = ByteString.CopyFromUtf8("海基"),
                    SecondRoleName = ByteString.CopyFromUtf8("侦探"),
                    LanguageId = 1
                }, 10021, SC_Init_Role_Gender_And_Name.Parser, onPush: _ => { });
                Assert(named.GenderResult == 0 && named.RoleNameResult == 0, "init name failed");

                var goodsRsp = await client.Request(20305, new CS_Charge_Goods_List
                {
                    Channel = ByteString.CopyFromUtf8("he"),
                    Region = ByteString.CopyFromUtf8("CHN")
                }, 20306, SC_Charge_Goods_List.Parser);
                Assert(goodsRsp.Result == 0 && goodsRsp.GoodsList.Count >= 15, "CS_Charge_Goods_List count");
                Assert(goodsRsp.GoodsList.Any(g => g.GoodsId == 100001 && g.Price.ToStringUtf8() == "6"),
                    "CS_Charge_Goods_List 100001 mismatch");
            }

            // 8. Re-query passport/role/query -> returns created role from MongoDB!
            var rolesAfterJson = await PostLysAsync(http, keyRing, "/v3/api/v3/passport/role/query",
                LysCryptoConstants.AccountService,
                new { roleQueryScope = "AUTO_ASSOCIATED", channelToken, heiToken },
                includeSignature: false,
                ct);
            using (var rolesDoc = JsonDocument.Parse(rolesAfterJson))
            {
                var list = rolesDoc.RootElement.GetProperty("list");
                Assert(list.GetArrayLength() == 1, "expected 1 role after creation");
                var role = list[0];
                Assert(role.GetProperty("roleUid").GetString() == roleId.ToString(), "roleUid mismatch");
                Assert(role.GetProperty("roleName").GetString() == "海基", "roleName mismatch");
                Assert(role.GetProperty("sdkUid").GetString() == sdkUid, "role sdkUid mismatch");
                Assert(role.GetProperty("extParams").GetString()!.Contains("\"level\":1", StringComparison.Ordinal),
                    "role extParams missing level");
            }

            // 9. queryAllProducts + payment order lifecycle
            var productsJson = await PostLysAsync(http, keyRing, "/apiv3/game/client/queryAllProducts",
                LysCryptoConstants.PaymentService,
                new
                {
                    appId = "silver",
                    gamePlatform = "windows_release",
                    packageName = "com.happyelements.silverpalace.pc",
                    sdkUid,
                    countryCode = "CN",
                    version = 0
                },
                includeSignature: false,
                ct);
            using (var pDoc = JsonDocument.Parse(productsJson))
            {
                Assert(pDoc.RootElement.GetProperty("version").GetInt32() == 10, "products version");
                Assert(pDoc.RootElement.GetProperty("countryCode").GetString() == "CN", "products countryCode");
                var products = pDoc.RootElement.GetProperty("products");
                Assert(products.GetArrayLength() >= 15, "products count");
                var p0 = products.EnumerateArray().First(p => p.GetProperty("goodsId").GetString() == "100001");
                Assert(p0.GetProperty("price").GetString() == "6.00" &&
                       p0.GetProperty("showPrice").GetString() == "￥6.00", "product 100001 price");
            }

            var initOrderJson = await PostLysAsync(http, keyRing, "/apiv3/payment-v2/safe-init3",
                LysCryptoConstants.PaymentService,
                new { goodsId = "100001", sdkUid, roleId = roleId.ToString(), channelName = "he" },
                includeSignature: false,
                ct);
            using var ioDoc = JsonDocument.Parse(initOrderJson);
            var orderId = ioDoc.RootElement.GetProperty("orderId").GetString()!;
            Assert(!string.IsNullOrEmpty(orderId), "init orderId empty");

            var payOrderJson = await PostLysAsync(http, keyRing, "/apiv3/payment-v2/pay",
                LysCryptoConstants.PaymentService, new { orderId }, includeSignature: false, ct);
            using (var poDoc = JsonDocument.Parse(payOrderJson))
                Assert(poDoc.RootElement.GetProperty("paid").GetBoolean(), "order not paid");

            var checkJson = await PostLysAsync(http, keyRing, "/apiv3/service-v2/order/check",
                LysCryptoConstants.PaymentService, new { orderIds = new[] { orderId } }, includeSignature: false, ct);
            using (var coDoc = JsonDocument.Parse(checkJson))
                Assert(coDoc.RootElement.GetProperty("orders")[0].GetProperty("status").GetString() == "paid",
                    "order check status mismatch");

            // 10. Directory / Support / Compliance / Telemetry endpoints
            using (var urlDoc = JsonDocument.Parse(await http.GetStringAsync(
                       "/1.0/Release/query_client_url?branch=1.0&tag=Release&plat=Win64&env=Release&ver=1.0.0.0", ct)))
            {
                Assert(urlDoc.RootElement.GetProperty("ReqResult").GetString() == "OK", "query_client_url");
                var cnUrls = urlDoc.RootElement.GetProperty("Data").GetProperty("urls").GetProperty("CN").GetProperty("urls");
                Assert(cnUrls.GetProperty("ServerUrl").GetString()!.EndsWith("/server_info", StringComparison.Ordinal) &&
                       !cnUrls.GetProperty("ServerUrl").GetString()!.Contains("/1.0/Release/", StringComparison.Ordinal),
                    "ServerUrl must not embed /1.0/Release prefix");
            }
            Assert((await http.GetStringAsync("/1.0/Release/query_quality_device", ct)) == "{}", "query_quality_device");
            using (var verDoc = JsonDocument.Parse(await http.GetStringAsync("/1.0/Release/queryversionres?ver=1.0.0.0", ct)))
                Assert(verDoc.RootElement.GetProperty("ReqResult").GetString() == "OK", "queryversionres");
            using (var noticeDoc = JsonDocument.Parse(await http.GetStringAsync("/1.0/Release?language=zh_CN", ct)))
                Assert(noticeDoc.RootElement.GetProperty("code").GetInt32() == 20000, "notices");
            var locJson = await PostLysAsync(http, keyRing, "/api/v3/localization/getCurrentVersion",
                LysCryptoConstants.ClientSupportService,
                new { appId = "silver", platform = "windows_release", clientType = "pc" },
                includeSignature: false,
                ct);
            using (var locDoc = JsonDocument.Parse(locJson))
                Assert(locDoc.RootElement.GetProperty("fallback").GetBoolean(), "localization fallback");
            using (var collectRsp = await http.PostAsync("/collect", new ByteArrayContent([]), ct))
                Assert(collectRsp.StatusCode == HttpStatusCode.NoContent, "collect 204");
            using (var rnDoc = JsonDocument.Parse(await http.GetStringAsync("/api/v1/realnames?gameUserId=TESTUID", ct)))
                Assert(rnDoc.RootElement.GetProperty("data").GetProperty("info").GetProperty("isAdult").GetString() == "adult",
                    "realnames info.isAdult");

            // 10b. /dev/lys returns live P-256 serverPublicKeyBase64
            using (var lysDoc = JsonDocument.Parse(await http.GetStringAsync("/dev/lys", ct)))
                Assert(lysDoc.RootElement.GetProperty("serverPublicKeyBase64").GetString() == keyRing.ServerPublicKeyBase64,
                    "/dev/lys public key mismatch");

            // 10c. cube-gateway AES-128-CBC roundtrip (IV = MD5(timestamp + cubeKey))
            const string cubeTs = "1798108782865";
            var statusPlainReq = JsonSerializer.Serialize(new { releaseChannel = "windows_release", gameUserId = sdkUid, status = "online" });
            var statusCipherReq = HeSdkCipher.EncryptCubePayload(dispatchOptions.CubeKey, cubeTs, statusPlainReq);
            using (var statusReq = new HttpRequestMessage(HttpMethod.Post,
                       $"/api/v1/statuses?appId={dispatchOptions.CubeAppId}&encryption=aes-128-cbc&timestamp={cubeTs}"))
            {
                statusReq.Content = new StringContent(statusCipherReq, Encoding.UTF8, "text/plain");
                using var statusRsp = await http.SendAsync(statusReq, ct);
                statusRsp.EnsureSuccessStatusCode();
                var cipherRsp = await statusRsp.Content.ReadAsStringAsync(ct);
                Assert(HeSdkCipher.TryDecryptCubePayload(dispatchOptions.CubeKey, cubeTs, cipherRsp, out var plainRsp),
                    "cube-gateway statuses decrypt failed");
                using var statusDoc = JsonDocument.Parse(plainRsp);
                Assert(statusDoc.RootElement.GetProperty("code").GetInt32() == 0 &&
                       statusDoc.RootElement.GetProperty("data").GetProperty("success").GetBoolean(),
                    $"cube-gateway statuses unexpected payload: {plainRsp}");
            }
            using (var rnEncRsp = await http.GetAsync(
                       $"/api/v1/realnames?appId={dispatchOptions.CubeAppId}&encryption=aes-128-cbc&gameUserId={sdkUid}&timestamp={cubeTs}", ct))
            {
                rnEncRsp.EnsureSuccessStatusCode();
                var cipherRsp = await rnEncRsp.Content.ReadAsStringAsync(ct);
                Assert(HeSdkCipher.TryDecryptCubePayload(dispatchOptions.CubeKey, cubeTs, cipherRsp, out var plainRsp),
                    "cube-gateway realnames decrypt failed");
                using var rnEncDoc = JsonDocument.Parse(plainRsp);
                var info = rnEncDoc.RootElement.GetProperty("data").GetProperty("info");
                Assert(info.GetProperty("gameUserId").GetString() == sdkUid &&
                       info.GetProperty("isAdult").GetString() == "adult" &&
                       info.GetProperty("status").GetInt32() == 1,
                    $"cube-gateway realnames unexpected payload: {plainRsp}");
            }

            // 10d. Verify HotUpdate upstream proxy, auth substitution, memory+disk caching, fallback & PakKeys (10031 -> 10032)
            if (hotUpdate.HasManifest)
            {
                // Startup query from step 10 hit upstream once without auth; second query hits memory cache.
                Assert(mockHotUpdateHandler.StartupHits == 1,
                    $"Expected startup upstream hits=1 from step 10, got {mockHotUpdateHandler.StartupHits}");
                using (var startupDoc = JsonDocument.Parse(await http.GetStringAsync(
                           "/1.0/Release/queryversionres?ver=1.0.0.0", ct)))
                {
                    var s0 = startupDoc.RootElement.GetProperty("Data")[0];
                    Assert(s0.GetProperty("ver").GetString() == "1.0.0.0" &&
                           s0.GetProperty("hot_update").GetBoolean() &&
                           s0.GetProperty("fileinfo").GetArrayLength() == 1 &&
                           s0.GetProperty("fileinfo")[0].GetProperty("language").GetString() == "StartUp",
                        "queryversionres startup manifest mismatch");
                }
                Assert(mockHotUpdateHandler.StartupHits == 1,
                    $"Expected startup cache hit (hits=1), got {mockHotUpdateHandler.StartupHits}");

                // Formal query using player's LOCAL SPServer heiToken must substitute official token upstream.
                using (var verLiveDoc = JsonDocument.Parse(await http.GetStringAsync(
                           $"/1.0/Release/queryversionres?ver=1.0.0.0&udid=test-device-udid-001&hei_token={Uri.EscapeDataString(heiToken)}&channel_token={Uri.EscapeDataString(channelToken)}", ct)))
                {
                    Assert(verLiveDoc.RootElement.GetProperty("Ext").GetString() == $"userid:{sdkUid}",
                        "queryversionres Ext userid mismatch");
                    var d0 = verLiveDoc.RootElement.GetProperty("Data")[0];
                    Assert(d0.GetProperty("ver").GetString() == "1.0.0.42" &&
                           d0.GetProperty("hot_update").GetBoolean() &&
                           d0.GetProperty("upstreamMarker").GetString() == "live-official" &&
                           d0.GetProperty("addr").GetString() == "https://spcdnprod.happyelement.com.cn" &&
                           d0.GetProperty("addrs").GetArrayLength() == 3 &&
                           d0.GetProperty("fileinfo").GetArrayLength() == hotUpdate.FileInfo.Count &&
                           d0.GetProperty("zipinfo").GetArrayLength() == hotUpdate.ZipInfo.Count,
                        "queryversionres live proxied HotUpdate manifest mismatch");
                }
                Assert(mockHotUpdateHandler.FormalHits == 1,
                    $"Expected formal upstream hits=1, got {mockHotUpdateHandler.FormalHits}");
                Assert(Directory.GetFiles(hotUpdateCacheDir, "manifest_*.json").Length >= 2,
                    "Expected persisted manifest_*.json files in HotUpdateCacheDirectory");

                // Second formal query with a different client ver hits the same formal cache entry.
                using (var verCachedDoc = JsonDocument.Parse(await http.GetStringAsync(
                           $"/1.0/Release/queryversionres?ver=1.0.0.42&udid=test-device-udid-001&hei_token={Uri.EscapeDataString(heiToken)}", ct)))
                {
                    Assert(verCachedDoc.RootElement.GetProperty("Data")[0].GetProperty("ver").GetString() == "1.0.0.42",
                        "cached formal manifest version mismatch");
                }
                Assert(mockHotUpdateHandler.FormalHits == 1,
                    $"Expected formal cache hit (hits=1), got {mockHotUpdateHandler.FormalHits}");

                // Invalidate freshness while upstream is offline -> must still serve cached 1.0.0.42.
                hotUpdateService.InvalidateFreshness();
                mockHotUpdateHandler.SimulateOffline = true;
                using (var staleDoc = JsonDocument.Parse(await http.GetStringAsync(
                           $"/1.0/Release/queryversionres?ver=1.0.0.42&udid=test-device-udid-001&hei_token={Uri.EscapeDataString(heiToken)}", ct)))
                {
                    Assert(staleDoc.RootElement.GetProperty("ReqResult").GetString() == "OK" &&
                           staleDoc.RootElement.GetProperty("Data")[0].GetProperty("ver").GetString() == "1.0.0.42",
                        "stale cache fallback failed when upstream offline");
                }

                // Fresh service instance reloads persisted disk cache across restarts.
                using (var restartedSvc = new HotUpdateManifestService(
                           dispatchOptions, hotUpdate, TimeProvider.System,
                           NullLogger<HotUpdateManifestService>.Instance, mockHotUpdateHandler))
                {
                    var probeCtx = new DefaultHttpContext();
                    probeCtx.Request.Scheme = "http";
                    probeCtx.Request.Host = new HostString("127.0.0.1", 5186);
                    probeCtx.Request.QueryString = new QueryString("?ver=1.0.0.42&env=Release&plat=Win64&region=cn_release&platform=windows_release&udid=test-device-udid-001");
                    var reloadedData = await restartedSvc.QueryManifestDataAsync(probeCtx, "1.0", "Release", true, ct);
                    Assert(reloadedData[0].GetProperty("ver").GetString() == "1.0.0.42" &&
                           reloadedData[0].GetProperty("upstreamMarker").GetString() == "live-official",
                        "disk cache reload across restart mismatch");
                }
                mockHotUpdateHandler.SimulateOffline = false;

                // GET /dev/hotupdate reports proxyEnabled=true and cached entries.
                using (var devHuDoc = JsonDocument.Parse(await http.GetStringAsync("/dev/hotupdate", ct)))
                {
                    Assert(devHuDoc.RootElement.GetProperty("proxyEnabled").GetBoolean() &&
                           devHuDoc.RootElement.GetProperty("hasUpstreamAuth").GetBoolean() &&
                           devHuDoc.RootElement.GetProperty("entries").GetArrayLength() >= 2,
                        "/dev/hotupdate status mismatch");
                }

                using var pakConn = await SilverConnection.ConnectAsync("127.0.0.1", gatePort, ct);
                var pakClient = new NetworkChecks.Client(pakConn, ct);
                var allPakKeys = new List<PakKey>();
                var pakDone = false;
                var firstPakRsp = await pakClient.Request(10031, new CS_Pak_Key_Query
                {
                    Env = ByteString.CopyFromUtf8("Release"),
                    Plat = ByteString.CopyFromUtf8("Win64"),
                    Region = ByteString.CopyFromUtf8("cn_release"),
                    Version = ByteString.CopyFromUtf8(hotUpdate.Version),
                    Platform = ByteString.CopyFromUtf8("windows_release")
                }, 10032, SC_Pak_Key_Ntf.Parser, onPush: _ => { });
                allPakKeys.AddRange(firstPakRsp.PakKeys);
                pakDone = firstPakRsp.IsFinished;
                while (!pakDone)
                {
                    var nextPkg = await pakConn.ReceiveAsync(ct) ?? throw new EndOfStreamException("SC_Pak_Key_Ntf ended early");
                    Assert(nextPkg.Head.Cmd == 10032, $"Expected 10032, got {nextPkg.Head.Cmd}");
                    var nextNtf = SC_Pak_Key_Ntf.Parser.ParseFrom(nextPkg.Body);
                    allPakKeys.AddRange(nextNtf.PakKeys);
                    pakDone = nextNtf.IsFinished;
                }
                Assert(allPakKeys.Count == hotUpdate.PakKeys.Count &&
                       allPakKeys.Count == 1010 &&
                       allPakKeys.Any(k => k.Id == 0 && !k.Key.IsEmpty),
                    $"SC_Pak_Key_Ntf count {allPakKeys.Count} != {hotUpdate.PakKeys.Count} (expected 1010 including id=0)");
            }

            // 11. Ban via /dev/accounts/{id}/ban (with X-Palace-Dev: 1) blocks server_info and TCP login
            using (var banReq = new HttpRequestMessage(HttpMethod.Post, $"/dev/accounts/{sdkUid}/ban"))
            {
                banReq.Headers.Add("X-Palace-Dev", "1");
                banReq.Content = JsonContent.Create(new { banEndTime = -1L, reason = "check_ban" });
                using var banRsp = await http.SendAsync(banReq, ct);
                banRsp.EnsureSuccessStatusCode();
            }
            using (var bannedSi = JsonDocument.Parse(await http.GetStringAsync(serverInfoUrl, ct)))
                Assert(bannedSi.RootElement.GetProperty("Code").GetInt32() == 1039, "banned server_info code");
            using (var bannedConn = await SilverConnection.ConnectAsync("127.0.0.1", gatePort, ct))
            {
                var client = new NetworkChecks.Client(bannedConn, ct);
                var bannedLogin = await client.Request(10001, new CS_Account_Login
                {
                    HeiToken = ByteString.CopyFromUtf8(heiToken),
                    ChannelToken = ByteString.CopyFromUtf8(channelToken),
                    ChannelUid = ByteString.CopyFromUtf8(channelUid)
                }, 10002, SC_Account_Login.Parser);
                Assert(bannedLogin.Result == (int)EnmTextCode.EnmTextAccLoginAccountBan &&
                       bannedLogin.BlackInfo is { BanType: 1, EndTime: -1 },
                    $"banned TCP login mismatch: {bannedLogin}");
            }
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            await gateway.StopAsync(CancellationToken.None);
        }
    }

    private static async Task<string> PostLysAsync(
        HttpClient http,
        LysKeyRing keyRing,
        string path,
        string service,
        object payload,
        bool includeSignature,
        CancellationToken ct)
    {
        using var session = new LysCryptoSession(keyRing.ServerPublicKeyBase64, service);
        var json = JsonSerializer.Serialize(payload);
        var encrypted = session.EncryptRequest(json, includeSignature: includeSignature);
        using var req = new HttpRequestMessage(HttpMethod.Post, path);
        encrypted.ApplyTo(req);
        using var rsp = await http.SendAsync(req, ct);
        rsp.EnsureSuccessStatusCode();
        var body = await rsp.Content.ReadAsStringAsync(ct);
        var rspSign = rsp.Headers.TryGetValues(LysCryptoConstants.HeaderSign, out var values)
            ? values.FirstOrDefault()
            : null;
        return session.DecryptResponseJson(body, rspSign, encrypted.Timestamp, encrypted.Nonce,
            requireCodeZero: true, requireSignature: includeSignature);
    }

    private sealed class MockHotUpdateHandler(HotUpdateCatalog seed) : HttpMessageHandler
    {
        public int StartupHits;
        public int FormalHits;
        public volatile bool SimulateOffline;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (SimulateOffline)
                throw new HttpRequestException("Simulated upstream offline");

            var qs = QueryHelpers.ParseQuery(request.RequestUri?.Query ?? "");
            var hasHei = qs.TryGetValue("hei_token", out var heiVals) && !string.IsNullOrWhiteSpace(heiVals.FirstOrDefault());
            var hasUdid = qs.TryGetValue("udid", out var udidVals) && !string.IsNullOrWhiteSpace(udidVals.FirstOrDefault());

            string body;
            if (!hasHei && !hasUdid)
            {
                Interlocked.Increment(ref StartupHits);
                var startupEntry = new
                {
                    ver = "1.0.0.0",
                    addr = "https://spcdnprod.happyelement.com.cn",
                    addrs = new[] { "https://spcdnprod.happyelement.com.cn", "https://spcdnob.leyuansu.com", "https://spcdnob.happyelement.cn" },
                    enableAuth = false,
                    hot_update = true,
                    audit = false,
                    hasPreDownload = false,
                    totalsize = seed.StartupTotalSize,
                    fileinfo = seed.StartupFileInfo,
                    zipinfo = seed.StartupZipInfo
                };
                body = JsonSerializer.Serialize(new { ReqResult = "OK", ErrorCode = "", Ext = "userid:", Data = new[] { startupEntry } });
            }
            else if (heiVals.FirstOrDefault() != "official-valid-hei-token")
            {
                body = "{\"ReqResult\":\"Failed\",\"ErrorCode\":\"AuthFailed\",\"Ext\":\"sdk response result 201\",\"Data\":null}";
            }
            else
            {
                Interlocked.Increment(ref FormalHits);
                var formalEntry = new
                {
                    ver = "1.0.0.42",
                    upstreamMarker = "live-official",
                    addr = "https://spcdnprod.happyelement.com.cn",
                    addrs = new[] { "https://spcdnprod.happyelement.com.cn", "https://spcdnob.leyuansu.com", "https://spcdnob.happyelement.cn" },
                    enableAuth = false,
                    hot_update = true,
                    audit = false,
                    hasPreDownload = false,
                    totalsize = seed.TotalSize,
                    fileinfo = seed.FileInfo,
                    zipinfo = seed.ZipInfo
                };
                body = JsonSerializer.Serialize(new { ReqResult = "OK", ErrorCode = "", Ext = "userid:OFFICIAL", Data = new[] { formalEntry } });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception($"DispatchHttpChecks failed: {message}");
    }
}
