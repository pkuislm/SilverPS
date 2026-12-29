using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Pb.Network;
using SilverPalace.Admin;
using SilverPalace.Capture;
using SilverPalace.Database;
using SilverPalace.Diagnostics.Replay;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Inventory;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Http;
using SilverPalace.Http.Services;
using SilverPalace.Resource;
using SilverPalace.Serialization;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Diagnostics;

/// <summary>Runs inside the published Native AOT binary to verify resources, protobuf, JSON, and Kestrel Minimal APIs.</summary>
public static class AotSmoke
{
    public static async Task<int> RunAsync(string[] args)
    {
        var tempDir = Directory.CreateTempSubdirectory("sp-aot-smoke-");
        try
        {
            var snapshotDir = ResolveSnapshot(GetArgValue(args, "--snapshot"));
            var catalog = ResourceCatalog.Load(snapshotDir);
            var hotUpdate = HotUpdateCatalog.LoadOrEmpty(snapshotDir);

            // 1. Verify MonsterAttributeCatalog + BattleMonsters.json + FunctionalNpcPositionCatalog
            var monsterCatalog = new MonsterAttributeCatalog(catalog.Tables);
            Check(monsterCatalog.MappedAttributeCount >= 128,
                $"Expected >= 128 mapped client AttrIds, got {monsterCatalog.MappedAttributeCount}");

            var npcPositions = new FunctionalNpcPositionCatalog(catalog.Tables);
            Check(npcPositions.Count >= 1200,
                $"Expected >= 1200 functional NPC positions, got {npcPositions.Count}");
            Check(npcPositions.TryGet(17010100, out var cafeNpc) &&
                cafeNpc.Pos is { X: 13983752, Y: 3287555, Z: 3214152 } &&
                cafeNpc.Rot is { X: 0, Y: 18000, Z: 0 },
                "FunctionalNpcPositionCatalog missing/mismatched cafe barista 17010100");
            Check(npcPositions.TryGet(281304001, out var clueBoard) &&
                clueBoard.Pos is { X: 13322352, Y: 3228187, Z: 3306839 },
                "FunctionalNpcPositionCatalog missing/mismatched clue board 281304001");

            // 2. Verify schedules & mail config
            var actSchedule = new ActivityScheduleService(catalog.Tables, TimeProvider.System,
                Path.Combine(tempDir.FullName, "activity.json"));
            Check(actSchedule.Snapshot().Activities.Count > 0, "ActivitySchedule empty");
            var gachaSchedule = new GachaScheduleService(catalog.Tables, TimeProvider.System,
                Path.Combine(tempDir.FullName, "gacha.json"));
            Check(gachaSchedule.Snapshot().Pools.Count > 0, "GachaSchedule empty");
            var mailOptions = new MailOptions();
            Check(mailOptions.LoadResolvedMails(AppContext.BaseDirectory).Count >= 0, "MailOptions failed");

            // 3. Verify AdminCatalog BrowseTable JSON serialization (boxed Dictionary<string, object?>[])
            var adminCatalog = new AdminCatalog(catalog.Tables, catalog);
            var lookup = adminCatalog.BrowseTable("P_ItemTable", null, 5);
            Check(lookup.Rows.Length > 0, "AdminCatalog.BrowseTable returned no rows");
            var lookupJson = AotJson.Serialize(lookup, AotJson.Camel);
            Check(lookupJson.Contains("P_ItemTable", StringComparison.Ordinal), "AdminCatalog JSON serialization failed");

            // 4. Verify reflection-free ReplayDiffEngine descriptor parser map
            var loginRsp = new SC_Account_Login { WorldId = 975, Userid = ByteString.CopyFromUtf8("aot_test") };
            var decodedLogin = ReplayDiffEngine.DecodeBody((uint)Cmd.ScAccountLogin, loginRsp.ToByteString(), catalog, 0, 975);
            Check(decodedLogin.ToJsonString().Contains("975", StringComparison.Ordinal), "SC_Account_Login decode failed");

            var battleRow = BattleDataCipher.Encrypt(1001UL, 975u, 30001u, BattleDataCipher.EncodeRow(monsterCatalog.BuildRow(30001u)));
            var battleRsp = new SC_Get_Battle_Data_Rsp { BattleKey = 7 };
            battleRsp.Data.Add(new PBBattleData { AttrId = 30001u, Data = ByteString.CopyFrom(battleRow) });
            var decodedBattle = ReplayDiffEngine.DecodeBody((uint)Cmd.ScGetBattleDataRsp, battleRsp.ToByteString(), catalog, 1001UL, 975u);
            Check(decodedBattle.ToJsonString().Contains("279", StringComparison.Ordinal), "SC_Get_Battle_Data_Rsp decrypt/decode failed");

            // 5. Verify BSON defaults + full GameplayState JSON round-trip via source-generated AotJson.Exact
            BsonAot.ConfigureDefaults();
            var bson = new BsonDocument { { "hello", 1 }, { "arr", new BsonArray { 1, "ok" } } }.ToBson();
            var doc = BsonSerializer.Deserialize<BsonDocument>(bson);
            Check(doc["hello"].AsInt32 == 1 && doc["arr"].AsBsonArray.Count == 2, "BsonDocument round-trip failed");

            var state = BuildSampleGameplayState();
            var stateBytes = AotJson.SerializeToUtf8Bytes(state, AotJson.Exact);
            var roundTripped = AotJson.Deserialize<GameplayState>(stateBytes, AotJson.Exact)
                ?? throw new InvalidDataException("GameplayState round-trip returned null");
            Check(roundTripped.TeamLevel == 12 && roundTripped.Quests.Active.Count == 1
                && roundTripped.Quests.Active[0].Key == new QuestKey(1, 10001)
                && roundTripped.Teams.Normal[1].Members[1].Instance == 1001UL
                && roundTripped.ReturnPoint?.MapId == 205001001001UL
                && roundTripped.MealBuffs.ContainsKey(101u)
                && roundTripped.Mails.Count == 1
                && roundTripped.Letters.ContainsKey(31150007u),
                "GameplayState JSON round-trip mismatch");

            // 6. Verify Kestrel Minimal APIs + RDG + Lys encryption + CaptureApi end-to-end
            await CheckHttpEndpointsAsync(catalog, hotUpdate, tempDir.FullName);

            Console.WriteLine($"PASS  Native AOT self-test: {catalog.Version} ({catalog.TableCount} tables, {monsterCatalog.MappedAttributeCount} attrs), protobuf, GameplayState JSON, and Kestrel Minimal APIs");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL  Native AOT self-test: {ex}");
            return 1;
        }
        finally
        {
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    private static GameplayState BuildSampleGameplayState()
    {
        var state = new GameplayState
        {
            TeamLevel = 12,
            TeamExp = 345,
            WorldLevel = 2,
            ReturnPoint = new ReturnPoint(205001001001UL, [1, 2, 3], [0, 90, 0]),
            TimeLock = new QuestKey(1, 10002),
            MealBuffs = { [101u] = new MealBuff(1000, 3) },
            Gacha = new GachaState
            {
                FirstMultiDone = true,
                Pools = { [1001u] = new SavedGachaPoolState { AccumulateDrawCount = 10 } },
                TypePity = { [1u] = new SavedGachaTypePity { SsrPity = 10 } },
                CharacterObtainCounts = { [1001u] = 1 }
            },
            Affinities =
            {
                [1001UL] = new SavedAffinityInfo
                {
                    Level = 2,
                    ReadIntelIds = [1004001u],
                    CompletedDateTaskIds = [111003u],
                    InviteLocationCounts = { [1u] = 1u },
                    InviteScenarioIds = { [1u] = [101u] }
                }
            },
            DailyInviteRemainingCnt = 3,
            MemoirEvents = [new SavedMemoirEvent { CharUid = 1001UL, Id = 1, EventType = 5 }],
            Letters = { [31150007u] = new SavedLetter { Id = 31150007u, State = 1 } },
            LettersSeeded = true,
            DungeonRewardSelections = { [20101UL] = new SavedDungeonRewardSelection { SelectDropId = 100, ContinuousTimes = 2 } },
            Houses = { [100100201u] = new SavedHouseInfo { HouseId = 100100201u, Owned = true, State = 2, Level = 2 } },
            HouseSys = new SavedHouseSysState { Level = 2, Exp = 50, CurTargetGroup = 1 },
            Equipments = { [1UL] = new SavedEquipment { Uid = 1UL, Tid = 13051001u, RefineLevels = [1u] } },
            Vehicles = { [1001UL] = new SavedVehicle { Uid = 1001UL, Id = 1001, SkinIds = [201001001] } },
            MapTrackedTargets = [new SavedMapTrackTarget { MapId = 100001001001UL, TagType = 1, TagId = 10 }],
            Wanted = new SavedWantedState { CreditLevel = 1, ActiveTalents = [1u], PassedIds = [101u] },
            Balatro = new SavedBalatroState { LevelId = 1, Gold = 4, ClearedLevels = [1u], PassCount = 1 },
            HorseRace = new SavedHorseRaceState { UnlockedTracks = [1u], BestScores = { [1u] = 5000u }, FinishCount = 1 },
            Coffee = new SavedCoffeeState { StageScores = { [1u] = 100u }, FinishCount = 1 },
            Hunt = new SavedHuntState { AcceptedEntries = [1u] },
            Profile = new SavedProfileCosmetics { HeadFrameId = 22220001u, Introduction = "AOT" },
            Mails = [new SavedMail { MailId = 1001, Title = "AOT", Items = [new SavedMailItem(1, 10)] }],
            BigMonthCard = new SavedBigMonthCardState { Level = 2, ClaimedFreeLevels = [1u] },
            BlindboxDraws = { [1020u] = [new SavedBlindboxRecord { DropId = 100, DrawTime = 1 }] }
        };
        state.Quests.Active.Add(new QuestProgress { Key = new QuestKey(1, 10001), Step = 1000101, Activated = true });
        state.Characters.Owned[1001UL] = new OwnedCharacter { InstId = 1001UL, CharacterId = 1001, Level = 10 };
        state.Motives.Owned[2001UL] = new OwnedMotive { Uid = 2001UL, MotiveId = 1001, Level = 5 };
        state.Teams.Normal[1] = new SavedTeam
        {
            Id = 1,
            Name = "Team1",
            Members = { [1u] = new TeamMember(1001UL, new Dictionary<uint, uint>()) }
        };
        return state;
    }

    private static async Task CheckHttpEndpointsAsync(ResourceCatalog catalog, HotUpdateCatalog hotUpdate, string tempDir)
    {
        var dispatchOptions = new DispatchOptions
        {
            Enabled = true,
            AutoCreateAccount = true,
            SilverPort = 30028,
            HotUpdateProxyEnabled = false,
            LysKeyFile = Path.Combine(tempDir, "lys-aot-key.pem"),
            HotUpdateCacheDirectory = Path.Combine(tempDir, "hotupdate")
        };
        var captureOptions = new CaptureOptions
        {
            Enabled = true,
            DataDirectory = Path.Combine(tempDir, "capture")
        };
        using var keyRing = new LysKeyRing(dispatchOptions);
        using var hotUpdateService = new HotUpdateManifestService(
            dispatchOptions, hotUpdate, TimeProvider.System, NullLogger<HotUpdateManifestService>.Instance);
        using var captureHttp = new HttpClient();
        var captureStore = new CaptureStore(captureOptions);
        var captureService = new LysCaptureService(captureHttp, captureOptions, captureStore, TimeProvider.System,
            NullLogger<LysCaptureService>.Instance);

        var accounts = new MemoryAccountStore();
        var roles = new MemoryPlayerStore();
        await using var dispatcher = new PlayerDispatcher();
        var world = new WorldSessions(TimeProvider.System);

        var logErrors = new List<string>();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        AotJson.ConfigureHttp(builder.Services);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Logging.AddProvider(new ErrorLogProvider(logErrors));
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton(hotUpdate);
        builder.Services.AddSingleton(hotUpdateService);
        builder.Services.AddSingleton(catalog.Tables);
        builder.Services.AddSingleton<ITableManager>(catalog.Tables);
        builder.Services.AddSingleton(dispatchOptions);
        builder.Services.AddSingleton(captureOptions);
        builder.Services.AddSingleton(captureStore);
        builder.Services.AddSingleton(captureService);
        builder.Services.AddSingleton<IAccountStore>(accounts);
        builder.Services.AddSingleton<IPlayerStore>(roles);
        builder.Services.AddSingleton<IRoleStore>(roles);
        builder.Services.AddSingleton(keyRing);
        builder.Services.AddSingleton<IdentityTokenIssuer>();
        builder.Services.AddSingleton(new SdkProductCatalog(catalog.Tables));
        builder.Services.AddSingleton<LocalPaymentOrderStore>(static _ =>
            throw new NotSupportedException("LocalPaymentOrderStore is unavailable in --aot-self-test"));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(world);
        builder.Services.AddSingleton(dispatcher);
        builder.Services.AddSingleton<PlayerService>();

        await using var app = builder.Build();
        Exception? lastServerError = null;
        string? lastServerPath = null;
        app.Use(async (ctx, next) =>
        {
            try { await next(ctx); }
            catch (Exception ex)
            {
                lastServerError = ex;
                lastServerPath = $"{ctx.Request.Method} {ctx.Request.Path}{ctx.Request.QueryString}";
                throw;
            }
        });
        app.MapDevelopmentApi(catalog);
        app.MapDispatchRoutes();
        app.MapCaptureApi();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };

        try
        {
            await CheckGetAsync(http, "/health", body =>
            {
                using var doc = JsonDocument.Parse(body);
                Check(doc.RootElement.GetProperty("version").GetString() == catalog.Version, "/health version mismatch");
            });

            await CheckGetAsync(http, "/dev/lys", body =>
            {
                using var doc = JsonDocument.Parse(body);
                Check(doc.RootElement.GetProperty("serverPublicKeyBase64").GetString() == keyRing.ServerPublicKeyBase64,
                    "/dev/lys public key mismatch");
            });

            await CheckGetAsync(http, "/1.0/Release/query_client_url?region=cn_release", body =>
                Check(body.Contains("\"OK\"", StringComparison.Ordinal), "query_client_url failed"));

            await CheckGetAsync(http, "/1.0/Release/queryversionres?ver=1.0.0.0", body =>
                Check(body.Contains("\"OK\"", StringComparison.Ordinal), "queryversionres failed"));

            await CheckGetAsync(http, "/1.0/Release?language=zh_CN", body =>
                Check(body.Contains("20000", StringComparison.Ordinal), "notices regex route failed"));

            await CheckGetAsync(http, "/api/v1/realnames?gameUserId=AOTTEST", body =>
                Check(body.Contains("\"adult\"", StringComparison.Ordinal), "realnames failed"));

            await CheckGetAsync(http, "/capture/api/routes", body =>
                Check(body.Contains("\"routes\"", StringComparison.Ordinal), "capture routes failed"));

            // Lys-encrypted round-trip on /v3/api/v3/safeCode
            using var clientSession = new LysCryptoSession(keyRing.ServerPublicKeyBase64, LysCryptoConstants.AccountService);
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var nonce = "aotnonce";
            var encReq = clientSession.EncryptRequest("{\"phone\":\"13800000000\"}", ts, nonce, includeSignature: true);
            using var req = new HttpRequestMessage(HttpMethod.Post, "/v3/api/v3/safeCode");
            encReq.ApplyTo(req);
            using var rsp = await http.SendAsync(req);
            rsp.EnsureSuccessStatusCode();
            var envelope = await rsp.Content.ReadAsStringAsync();
            using var envDoc = JsonDocument.Parse(envelope);
            var cipherRsp = envDoc.RootElement.GetProperty("data").GetString()!;
            var rspSign = rsp.Headers.GetValues(LysCryptoConstants.HeaderSign).Single();
            var decrypted = clientSession.DecryptResponsePayload(cipherRsp, rspSign, ts, nonce, requireSignature: true);
            var decryptedText = Encoding.UTF8.GetString(decrypted);
            Check(decryptedText.Contains("coolDownSeconds", StringComparison.Ordinal), "Lys safeCode round-trip failed");
        }
        catch (Exception ex) when (lastServerError is not null || logErrors.Count > 0)
        {
            var detail = lastServerError is not null
                ? $"{lastServerPath}: {lastServerError}"
                : string.Join(Environment.NewLine, logErrors);
            throw new InvalidOperationException($"HTTP check failed: {detail}", ex);
        }
    }

    private static async Task CheckGetAsync(HttpClient http, string path, Action<string> verify)
    {
        using var rsp = await http.GetAsync(path);
        var body = await rsp.Content.ReadAsStringAsync();
        if (!rsp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {path} returned {(int)rsp.StatusCode}: {body}");
        verify(body);
    }

    private static string ResolveSnapshot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var local = Path.Combine(AppContext.BaseDirectory, "Resources");
        if (File.Exists(Path.Combine(local, "Snapshot.json"))) return local;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "Resources");
            if (File.Exists(Path.Combine(candidate, "Snapshot.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("Resources/Snapshot.json not found. Pass --snapshot <path>.");
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ErrorLogProvider(List<string> errors) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ErrorLogger(categoryName, errors);
        public void Dispose() { }
    }

    private sealed class ErrorLogger(string category, List<string> errors) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (errors)
                errors.Add($"[{category}] {formatter(state, exception)} {exception}");
        }
    }

    private sealed class MemoryAccountStore : IAccountStore
    {
        public Task<AccountRecord?> FindByTokenAsync(string? heiToken, string? channelToken) => Task.FromResult<AccountRecord?>(null);
        public Task<AccountRecord?> FindByIdentifierAsync(string identifier) => Task.FromResult<AccountRecord?>(null);
        public Task<AccountRecord?> FetchOrCreateTokenSessionAsync(TokenSessionRequest request, bool autoCreate) => Task.FromResult<AccountRecord?>(null);
        public Task<(AccountRecord? Account, string? Error)> LoginOrRegisterAsync(PassportLoginRequest request, bool autoCreate) => Task.FromResult<(AccountRecord?, string?)>((null, "disabled"));
        public Task<bool> ResetPasswordAsync(string accountOrPhoneOrEmail, string newPassword) => Task.FromResult(false);
        public Task<AccountRecord> CreateAccountAsync(string? phone, string? email, string? password, string? udid = null, string channelName = "mobile") => throw new NotSupportedException();
        public Task UpdateRelationsAsync(string? sdkUid, string? heiToken, string? channelUid, string? udid, string? nickname, string? platform, string? channelName) => Task.CompletedTask;
        public Task<AccountRecord?> SetMarketingSubscriptionAsync(string? heiToken, string? channelToken, bool enabled) => Task.FromResult<AccountRecord?>(null);
        public Task<AccountRecord?> SetBanAsync(string identifier, long banEndTimeUnixSeconds, string? reason) => Task.FromResult<AccountRecord?>(null);
        public Task<IReadOnlyList<AccountRecord>> ListAsync(int limit = 100) => Task.FromResult<IReadOnlyList<AccountRecord>>([]);
    }

    private sealed class MemoryPlayerStore : IPlayerStore, IRoleStore
    {
        public PlayerView Load(long playerId, bool create) => new(playerId, 1, new Dictionary<uint, long>());
        public Receipt Apply(long playerId, InventoryChange request, Func<long, long> changeQuantity) =>
            new(request.OperationId, request.ItemId, changeQuantity(0), 2, false);
        public Task<long?> FindRoleAsync(string account) => Task.FromResult<long?>(null);
        public Task<PassportRoleSummary?> FindRoleSummaryAsync(IReadOnlyList<string> candidateAccounts) => Task.FromResult<PassportRoleSummary?>(null);
        public Task<long> CreateRoleAsync(string account, string name, string secondName, ulong mapId, IReadOnlyDictionary<uint, uint> inventory) => Task.FromResult(1L);
        public (RoleProfile Profile, ulong Savepoint) Login(string account, long id, int day) =>
            (new RoleProfile(id, "AOT", "", 1, 205001001001UL, 205001001001UL, day), 0);
        public void InitializeName(long id, string name, string secondName, int gender) { }
    }
}
