using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Pb.Network;
using SilverPalace.Capture;
using SilverPalace.Database;
using SilverPalace.Game.Player;
using SilverPalace.Game.Systems;
using SilverPalace.Game.World;
using SilverPalace.Http;
using SilverPalace.Http.Services;
using SilverPalace.Logging;
using SilverPalace.Network;
using SilverPalace.Resource;
using SilverPalace.Serialization;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Admin;

public sealed class AdminServer : IHostedService, IAsyncDisposable
{
    private const string ResourcePrefix = "SilverPalace.Admin.Web.";
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.Now;

    private readonly AdminOptions _options;
    private readonly DispatchOptions _dispatch;
    private readonly ResourceCatalog _resourceCatalog;
    private readonly HotUpdateCatalog _hotUpdateCatalog;
    private readonly MongoRuntime _mongo;
    private readonly IAccountStore _accountStore;
    private readonly IGameplayStore _gameplayStore;
    private readonly WorldSessions _world;
    private readonly AdminCatalog _catalog;
    private readonly AdminAudit _audit;
    private readonly AdminBackups _backups;
    private readonly AdminCommands _commands;
    private readonly IServiceProvider _services;
    private readonly ConnectionRegistry? _connections;
    private readonly IMongoCollection<BsonDocument> _accountsCol;
    private readonly IMongoCollection<BsonDocument> _playersCol;

    private WebApplication? _app;

    public AdminServer(
        AdminOptions options,
        DispatchOptions dispatch,
        ResourceCatalog resourceCatalog,
        HotUpdateCatalog hotUpdateCatalog,
        MongoRuntime mongo,
        IAccountStore accountStore,
        IGameplayStore gameplayStore,
        WorldSessions world,
        AdminCatalog catalog,
        AdminAudit audit,
        AdminBackups backups,
        AdminCommands commands,
        IServiceProvider services,
        ConnectionRegistry? connections = null)
    {
        _options = options;
        _dispatch = dispatch;
        _resourceCatalog = resourceCatalog;
        _hotUpdateCatalog = hotUpdateCatalog;
        _mongo = mongo;
        _accountStore = accountStore;
        _gameplayStore = gameplayStore;
        _world = world;
        _catalog = catalog;
        _audit = audit;
        _backups = backups;
        _commands = commands;
        _services = services;
        _connections = connections;
        _accountsCol = mongo.Database.GetCollection<BsonDocument>("accounts");
        _playersCol = mongo.Database.GetCollection<BsonDocument>("players");
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return;

        if (_options.Port is < 1024 or > 65535)
            throw new ArgumentException($"Admin:Port must be in 1024..65535, got {_options.Port}.");

        var app = BuildApp();
        _app = app;
        await app.StartAsync(cancellationToken);
        SpLogger.Info($"Web admin console listening at http://127.0.0.1:{_options.Port}/", "Admin");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
            _app = null;
        }
    }

    private WebApplication BuildApp()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        AotJson.ConfigureHttp(builder.Services);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, _options.Port);
            k.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
        });

        var app = builder.Build();
        app.Use(SecurityMiddleware);

        MapStatic(app);
        MapOverview(app);
        MapPlayers(app);
        MapAccounts(app);
        MapActivities(app);
        MapGacha(app);
        MapHotUpdate(app);
        MapCapture(app);
        MapReplay(app);
        MapConsole(app);
        MapCatalog(app);
        MapBackups(app);
        MapSettings(app);
        MapAudit(app);

        return app;
    }

    private async Task SecurityMiddleware(HttpContext ctx, RequestDelegate next)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["X-Frame-Options"] = "DENY";
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

        var remoteIp = ctx.Connection.RemoteIpAddress;
        if (remoteIp is not null && !IPAddress.IsLoopback(remoteIp))
        {
            ctx.Response.StatusCode = 403;
            return;
        }

        var host = ctx.Request.Host;
        var hostName = host.Host.Trim('[', ']');
        var allowedHost = string.Equals(hostName, "127.0.0.1", StringComparison.Ordinal) ||
                          string.Equals(hostName, "localhost", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(hostName, "::1", StringComparison.Ordinal);
        if (!allowedHost || host.Port != _options.Port)
        {
            ctx.Response.StatusCode = 403;
            return;
        }

        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"http://{host}", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = 403;
            return;
        }

        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            if (ctx.Request.Headers["X-Admin-Request"].ToString() != "1")
            {
                ctx.Response.StatusCode = 403;
                await WriteJsonAsync(ctx.Response, new AdminErrorResponse("请从本机管理页面发起请求"));
                return;
            }

            // Allow empty POST/DELETE bodies without throwing 415; only reject non-JSON when a body is sent.
            if (!HttpMethods.IsGet(ctx.Request.Method) &&
                !HttpMethods.IsHead(ctx.Request.Method) &&
                ctx.Request.ContentLength is > 0 &&
                !ctx.Request.HasJsonContentType())
            {
                ctx.Response.StatusCode = 415;
                await WriteJsonAsync(ctx.Response, new AdminErrorResponse("请求体必须为 application/json"));
                return;
            }
        }

        try
        {
            await next(ctx);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidDataException or OverflowException or FormatException)
        {
            ctx.Response.StatusCode = 400;
            await WriteJsonAsync(ctx.Response, new AdminErrorResponse(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            ctx.Response.StatusCode = 404;
            await WriteJsonAsync(ctx.Response, new AdminErrorResponse(ex.Message));
        }
        catch (FileNotFoundException ex)
        {
            ctx.Response.StatusCode = 404;
            await WriteJsonAsync(ctx.Response, new AdminErrorResponse(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            ctx.Response.StatusCode = 409;
            await WriteJsonAsync(ctx.Response, new AdminErrorResponse(ex.Message));
        }
        catch (Exception ex)
        {
            SpLogger.Error($"Admin API error on {ctx.Request.Method} {ctx.Request.Path}: {ex.Message}", "Admin");
            ctx.Response.StatusCode = 500;
            await WriteJsonAsync(ctx.Response, new AdminErrorResponse("操作失败，详情见服务器日志。"));
        }
    }

    private static void MapStatic(WebApplication app)
    {
        var assembly = typeof(AdminServer).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                continue;

            var fileName = resourceName[ResourcePrefix.Length..];
            var contentType = Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".json" => "application/json; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".ico" => "image/x-icon",
                _ => null
            };
            if (contentType is null) continue;

            byte[]? cached = null;
            var route = string.Equals(fileName, "index.html", StringComparison.OrdinalIgnoreCase)
                ? "/"
                : "/" + fileName;

            app.MapGet(route, () =>
            {
                if (cached is null)
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName)!;
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    cached = ms.ToArray();
                }
                return Results.Bytes(cached, contentType);
            });
        }
    }

    private void MapOverview(WebApplication app)
    {
        app.MapGet("/api/overview", () =>
        {
            var process = Process.GetCurrentProcess();
            var conns = _connections?.Snapshot() ?? [];
            var mongoSw = Stopwatch.StartNew();
            var mongoOk = false;
            string? mongoError = null;
            long accountCount = 0;
            long playerCount = 0;
            try
            {
                _mongo.Database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
                accountCount = _accountsCol.EstimatedDocumentCount();
                playerCount = _playersCol.EstimatedDocumentCount();
                mongoOk = true;
            }
            catch (Exception ex)
            {
                mongoError = ex.Message;
            }
            mongoSw.Stop();

            var hotUpdateSvc = _services.GetService<HotUpdateManifestService>();
            var captureSvc = _services.GetService<LysCaptureService>();

            return new AdminOverviewResponse(
                _resourceCatalog.Version,
                _resourceCatalog.Coverage,
                StartedAt,
                (long)(DateTimeOffset.Now - StartedAt).TotalSeconds,
                conns.Length,
                _world.Count,
                accountCount,
                playerCount,
                playerCount,
                _resourceCatalog.TableCount,
                _resourceCatalog.Commands.Count,
                new AdminSnapshotSummary(
                    _resourceCatalog.Version,
                    _resourceCatalog.TableCount,
                    _resourceCatalog.Tables.LoadedNames.Count,
                    _resourceCatalog.MessageCount,
                    _resourceCatalog.Commands.Count),
                process.WorkingSet64,
                GC.GetTotalMemory(false),
                process.Threads.Count,
                new AdminMongoStatus(
                    mongoOk,
                    _mongo.IsLocal,
                    _mongo.Database.DatabaseNamespace.DatabaseName,
                    Math.Round(mongoSw.Elapsed.TotalMilliseconds, 1),
                    mongoError,
                    mongoError ?? $"{_mongo.Database.DatabaseNamespace.DatabaseName} ({(_mongo.IsLocal ? "便携模式" : "外部")})"),
                new AdminEndpointsInfo(
                    $"127.0.0.1:{(_options.TcpPort > 0 ? _options.TcpPort : _dispatch.SilverPort)}",
                    $"127.0.0.1:{_options.DispatchPort}",
                    $"127.0.0.1:{_options.Port}"),
                new AdminHotUpdateSummary(
                    _hotUpdateCatalog.HasManifest,
                    _hotUpdateCatalog.Version,
                    _hotUpdateCatalog.PakKeys.Count,
                    _dispatch.HotUpdateProxyEnabled,
                    hotUpdateSvc?.GetStatus()),
                captureSvc is not null,
                AdminLog.RecentErrors(8));
        });
    }

    private void MapPlayers(WebApplication app)
    {
        app.MapGet("/api/players", () =>
        {
            var conns = _connections?.Snapshot() ?? [];
            var result = new List<AdminOnlinePlayerItem>(conns.Length);
            foreach (var c in conns)
            {
                var p = c.Session.Player;
                var uid = p?.Id ?? c.Session.RoleId ?? 0;
                uint teamLevel = 0;
                uint worldLevel = 0;
                int charCount = 0;
                if (uid > 0)
                {
                    try
                    {
                        var (_, state) = _gameplayStore.LoadGameplay(uid);
                        if (state is not null)
                        {
                            teamLevel = state.TeamLevel;
                            worldLevel = state.WorldLevel;
                            charCount = state.Characters.Owned.Count;
                        }
                    }
                    catch
                    {
                        // Leave defaults if role is still being created.
                    }
                }

                result.Add(new AdminOnlinePlayerItem(
                    c.ConnectionId,
                    uid,
                    c.Session.Account ?? "",
                    p is not null,
                    p is not null ? p.Profile.Name : "连接中",
                    p?.Profile.SecondName ?? "",
                    p?.Profile.Gender ?? 0,
                    p?.Profile.MapId ?? 0,
                    teamLevel,
                    worldLevel,
                    charCount,
                    c.RemoteEndPoint,
                    c.RemoteEndPoint,
                    p is not null,
                    c.ConnectedAtMs,
                    c.LastActiveAtMs));
            }
            return result.ToArray();
        });

        app.MapGet("/api/players/{uid:long}", (long uid) =>
        {
            var doc = _playersCol.Find(new BsonDocument("_id", uid)).FirstOrDefault();
            if (doc is null)
                return AotJson.JsonResult(new AdminErrorResponse($"玩家 UID {uid} 不存在"), StatusCodes.Status404NotFound);

            var (view, state) = _gameplayStore.LoadGameplay(uid);
            var conn = _connections?.FindByRole(uid);

            var moneyTypes = _resourceCatalog.Tables.Rows<Pb.Resource.P_MoneyTable>()
                .Where(static m => m.ItemID != 0)
                .ToDictionary(static m => m.ItemID, static m => m.MoneyType);

            var currencies = view.Inventory
                .Where(kv => moneyTypes.ContainsKey(kv.Key))
                .OrderBy(kv => moneyTypes[kv.Key])
                .Select(kv => new AdminPlayerCurrencyItem(
                    kv.Key,
                    moneyTypes[kv.Key],
                    _catalog.GetItemName(kv.Key),
                    kv.Value))
                .ToArray();

            var inventory = view.Inventory
                .Where(kv => !moneyTypes.ContainsKey(kv.Key))
                .OrderBy(static kv => kv.Key)
                .Select(kv =>
                {
                    var itemInfo = _catalog.Items.FirstOrDefault(i => i.Id == kv.Key);
                    return new AdminPlayerInventoryItem(
                        kv.Key,
                        itemInfo?.Name ?? _catalog.GetItemName(kv.Key),
                        itemInfo?.Rare ?? 0,
                        kv.Value);
                })
                .ToArray();

            var characters = state is not null
                ? state.Characters.Owned.Values
                    .OrderBy(static c => c.InstId)
                    .Select(c =>
                    {
                        var charInfo = _catalog.Characters.FirstOrDefault(ch => ch.Id == c.CharacterId);
                        return new AdminPlayerCharacterItem(
                            c.InstId,
                            c.CharacterId,
                            charInfo?.Name ?? _catalog.GetCharacterName(c.CharacterId),
                            c.Level,
                            c.Exp,
                            c.BreakLevel,
                            charInfo?.RareType ?? 0,
                            c.InstId == state.Characters.MainInstanceId,
                            c.SkinId);
                    })
                    .ToArray()
                : [];

            var activeQuests = state is not null
                ? state.Quests.Active
                    .Select(static q => new AdminPlayerQuestItem(q.Key.Type, q.Key.Id, q.Step, q.Activated))
                    .ToArray()
                : [];

            return AotJson.JsonResult(new AdminPlayerDetailResponse(
                uid,
                doc.GetValue("account", "").AsString,
                doc.GetValue("name", "").AsString,
                doc.GetValue("secondName", "").AsString,
                doc.GetValue("gender", 0).ToInt32(),
                doc.GetValue("map", 0L).ToInt64(),
                doc.GetValue("worldMap", 0L).ToInt64(),
                view.Revision,
                doc.GetValue("updatedAtMs", 0L).ToInt64(),
                conn is not null,
                conn?.RemoteEndPoint,
                state?.TeamLevel ?? 1u,
                state?.TeamExp ?? 0u,
                state?.WorldLevel ?? 1u,
                activeQuests,
                state?.Quests.Finished.Count ?? 0,
                currencies,
                inventory,
                characters));
        });

        app.MapPost("/api/players/kick-all", () =>
        {
            var kicked = _commands.KickAll("web");
            return new AdminKickResponse(true, kicked, $"已断开 {kicked} 个连接");
        });

        app.MapPost("/api/players/{uid:long}/kick", (long uid) =>
        {
            var kicked = _commands.KickRole(uid, "web");
            return new AdminKickResponse(true, kicked, kicked > 0 ? $"已踢出 UID {uid}" : $"UID {uid} 当前不在线");
        });

        app.MapPost("/api/players/{uid:long}/give", async (long uid, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var itemId = ReadUInt(body, "itemId") ?? throw new ArgumentException("缺少 itemId");
            var count = ReadLong(body, "count") ?? ReadLong(body, "amount") ?? throw new ArgumentException("缺少 count");
            var msg = await _commands.GiveAsync(uid, itemId, count, "web");
            return new AdminSimpleOkResponse(true, msg);
        });

        app.MapPost("/api/players/{uid:long}/level", async (long uid, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var teamLevel = ReadUInt(body, "teamLevel") ?? throw new ArgumentException("缺少 teamLevel");
            var worldLevel = ReadUInt(body, "worldLevel");
            var msg = await _commands.SetLevelAsync(uid, teamLevel, worldLevel, "web");
            return new AdminSimpleOkResponse(true, msg);
        });

        app.MapPost("/api/players/{uid:long}/gender", async (long uid, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var gender = 0;
            if (body["gender"] is JsonValue gv)
            {
                if (gv.TryGetValue<int>(out var gInt))
                    gender = gInt;
                else if (gv.TryGetValue<string>(out var gStr))
                    gender = AdminCommands.ParseGender(gStr);
            }
            if (gender is not (1 or 2))
                throw new ArgumentException("gender 必须为 1/male 或 2/female");
            var msg = await _commands.SetGenderAsync(uid, gender, "web");
            return new AdminGenderResponse(true, gender, msg);
        });

        app.MapPost("/api/players/{uid:long}/unlock-character", async (long uid, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var charId = ReadUInt(body, "characterId") ?? ReadUInt(body, "id") ?? throw new ArgumentException("缺少 characterId");
            var msg = await _commands.UnlockCharacterAsync(uid, charId, "web");
            return new AdminSimpleOkResponse(true, msg);
        });
    }

    private void MapAccounts(WebApplication app)
    {
        app.MapGet("/api/accounts", async (string? q, string? filter, int? offset, int? limit) =>
        {
            var skip = Math.Max(0, offset ?? 0);
            var take = Math.Clamp(limit ?? 50, 1, 200);
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var query = q?.Trim() ?? "";
            var flt = filter?.Trim().ToLowerInvariant() ?? "";

            var mongoFilters = new List<FilterDefinition<BsonDocument>>();
            if (!string.IsNullOrEmpty(query))
            {
                var pattern = new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(query), "i");
                mongoFilters.Add(Builders<BsonDocument>.Filter.Or(
                    Builders<BsonDocument>.Filter.Regex("_id", pattern),
                    Builders<BsonDocument>.Filter.Regex("channelUid", pattern),
                    Builders<BsonDocument>.Filter.Regex("phone", pattern),
                    Builders<BsonDocument>.Filter.Regex("email", pattern),
                    Builders<BsonDocument>.Filter.Regex("udid", pattern),
                    Builders<BsonDocument>.Filter.Regex("nickname", pattern)));
            }

            if (flt == "banned")
            {
                mongoFilters.Add(Builders<BsonDocument>.Filter.Or(
                    Builders<BsonDocument>.Filter.Eq("banEndTime", -1L),
                    Builders<BsonDocument>.Filter.Gt("banEndTime", nowSec)));
            }
            else if (flt == "guest")
            {
                mongoFilters.Add(Builders<BsonDocument>.Filter.Eq("isGuest", true));
            }

            var finalFilter = mongoFilters.Count == 0
                ? FilterDefinition<BsonDocument>.Empty
                : Builders<BsonDocument>.Filter.And(mongoFilters);

            var total = await _accountsCol.CountDocumentsAsync(finalFilter);
            var docs = await _accountsCol.Find(finalFilter)
                .Sort(Builders<BsonDocument>.Sort.Descending("updatedAtMs"))
                .Skip(skip)
                .Limit(take)
                .ToListAsync();

            var items = new List<AdminAccountListItem>(docs.Count);
            foreach (var d in docs)
            {
                var sdkUid = d["_id"].AsString;
                var channelUid = d.GetValue("channelUid", "").AsString;
                var udid = OptionalString(d, "udid");
                var ownerKeys = new[] { sdkUid, channelUid, udid }.Where(static k => !string.IsNullOrWhiteSpace(k)).ToArray();
                var roleDoc = ownerKeys.Length > 0
                    ? await _playersCol.Find(Builders<BsonDocument>.Filter.In("account", ownerKeys)).FirstOrDefaultAsync()
                    : null;

                var roleId = roleDoc?["_id"].AsInt64;
                var online = roleId.HasValue && _connections?.FindByRole(roleId.Value) is not null;
                var banEnd = d.GetValue("banEndTime", 0L).ToInt64();
                AdminAccountRoleBrief? roleSummary = null;
                if (roleDoc is not null && roleId.HasValue)
                {
                    var (_, rState) = _gameplayStore.LoadGameplay(roleId.Value);
                    roleSummary = new AdminAccountRoleBrief(
                        roleId.Value,
                        roleDoc.GetValue("name", "").AsString,
                        roleDoc.GetValue("gender", 0).ToInt32(),
                        rState?.TeamLevel ?? 1u,
                        online);
                }

                items.Add(new AdminAccountListItem(
                    sdkUid,
                    d.GetValue("passportId", 0L).ToInt64(),
                    channelUid,
                    MaskPhone(OptionalString(d, "phone")),
                    MaskEmail(OptionalString(d, "email")),
                    udid,
                    d.GetValue("channelName", "mobile").AsString,
                    d.GetValue("platform", "windows_release").AsString,
                    OptionalString(d, "nickname"),
                    d.GetValue("isGuest", true).ToBoolean(),
                    banEnd,
                    OptionalString(d, "banReason"),
                    banEnd == -1 || banEnd > nowSec,
                    d.GetValue("createdAtMs", 0L).ToInt64(),
                    d.GetValue("updatedAtMs", 0L).ToInt64(),
                    roleId,
                    roleDoc is not null ? roleDoc.GetValue("name", "").AsString : null,
                    online,
                    roleSummary));
            }

            return new AdminAccountsPageResponse(total, skip, take, items.ToArray());
        });

        app.MapGet("/api/accounts/{id}", async (string id) =>
        {
            var account = await _accountStore.FindByIdentifierAsync(id);
            if (account is null)
                return AotJson.JsonResult(new AdminErrorResponse($"账号 '{id}' 不存在"), StatusCodes.Status404NotFound);

            var ownerKeys = new[] { account.SdkUid, account.ChannelUid, account.Udid }
                .Where(static k => !string.IsNullOrWhiteSpace(k))
                .ToArray();
            var roleDocs = ownerKeys.Length > 0
                ? await _playersCol.Find(Builders<BsonDocument>.Filter.In("account", ownerKeys)).ToListAsync()
                : [];

            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var roles = roleDocs.Select(r =>
            {
                var roleId = r["_id"].AsInt64;
                var (_, state) = _gameplayStore.LoadGameplay(roleId);
                return new AdminAccountRoleDetail(
                    roleId,
                    r.GetValue("account", "").AsString,
                    r.GetValue("name", "").AsString,
                    r.GetValue("secondName", "").AsString,
                    r.GetValue("gender", 0).ToInt32(),
                    state?.TeamLevel ?? 1u,
                    state?.WorldLevel ?? 1u,
                    state?.Characters.Owned.Count ?? 0,
                    r.GetValue("map", 0L).ToInt64(),
                    r.GetValue("updatedAtMs", 0L).ToInt64(),
                    _connections?.FindByRole(roleId) is not null);
            }).ToArray();

            var backups = _backups.List()
                .Where(b => string.Equals(b.AccountId, account.SdkUid, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            AdminAccountRoleBrief? firstRole = roles.Length > 0 ? new AdminAccountRoleBrief(
                roles[0].Uid,
                roles[0].Name,
                roles[0].Gender,
                roles[0].TeamLevel,
                roles[0].Online) : null;

            return AotJson.JsonResult(new AdminAccountDetailResponse(
                account.SdkUid,
                account.PassportId,
                account.ChannelUid,
                account.GetMaskedPhone(),
                account.GetMaskedEmail(),
                account.Udid,
                account.ChannelName,
                account.Platform,
                account.Nickname,
                account.IsGuest,
                account.BanEndTime,
                account.BanReason,
                account.IsBanned(nowSec),
                account.CreatedAtMs,
                account.UpdatedAtMs,
                firstRole,
                roles,
                backups));
        });

        app.MapPost("/api/accounts", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var phone = ReadString(body, "phone");
            var email = ReadString(body, "email");
            var password = ReadString(body, "password");
            var udid = ReadString(body, "udid");
            var channelName = ReadString(body, "channelName") ?? "mobile";

            var created = await _accountStore.CreateAccountAsync(phone, email, password, udid, channelName);
            _audit.Record("account-create", created.SdkUid, phone ?? email ?? "guest");
            return new AdminAccountCreatedResponse(
                true,
                created.SdkUid,
                created.PassportId,
                created.ChannelUid,
                created.GetMaskedPhone(),
                created.GetMaskedEmail(),
                created.IsGuest,
                "账号已创建");
        });

        app.MapPost("/api/accounts/{id}/ban", async (string id, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var reason = ReadString(body, "reason");
            long banEndTime;

            if (ReadBool(body, "permanent") == true)
            {
                banEndTime = -1;
            }
            else if (ReadLong(body, "banEndTime") is long explicitEnd)
            {
                banEndTime = explicitEnd;
            }
            else if (ReadLong(body, "minutes") is long mins && mins > 0)
            {
                banEndTime = DateTimeOffset.UtcNow.AddMinutes(mins).ToUnixTimeSeconds();
            }
            else if (ReadString(body, "duration") is string dur)
            {
                banEndTime = dur.Equals("perm", StringComparison.OrdinalIgnoreCase)
                    ? -1
                    : (long.TryParse(dur, out var m) && m > 0
                        ? DateTimeOffset.UtcNow.AddMinutes(m).ToUnixTimeSeconds()
                        : throw new ArgumentException("无效的封禁时长"));
            }
            else
            {
                throw new ArgumentException("缺少 banEndTime 或 minutes");
            }

            var msg = await _commands.BanAsync(id, banEndTime, reason, "web");
            return new AdminAccountBanResponse(true, banEndTime, msg);
        });

        app.MapPost("/api/accounts/{id}/unban", async (string id) =>
        {
            var msg = await _commands.UnbanAsync(id, "web");
            return new AdminSimpleOkResponse(true, msg);
        });

        app.MapPost("/api/accounts/{id}/backup", (string id) =>
        {
            var summary = _backups.CreateBackup(id);
            _audit.Record("backup", id, summary.Id);
            return new AdminBackupActionResponse(true, summary, $"已创建备份 {summary.Id}");
        });

        app.MapPost("/api/accounts/{id}/restore", async (string id, HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var backupId = ReadString(body, "backupId") ?? ReadString(body, "id");
            if (string.IsNullOrWhiteSpace(backupId))
            {
                backupId = _backups.FindLatestBackupIdForAccount(id)
                    ?? throw new ArgumentException($"账号 '{id}' 没有可用的备份文件");
            }
            var result = _backups.RestoreBackup(backupId);
            _audit.Record("backup-restore", id, $"{backupId} (accounts={result.RestoredAccounts}, players={result.RestoredPlayers})");
            return new AdminRestoreActionResponse(true, result, $"已从备份 {backupId} 恢复");
        });

        app.MapPost("/api/accounts/{id}/reset", (string id) =>
        {
            var result = _backups.ResetAccount(id);
            _audit.Record("account-reset", result.AccountId, $"deletedPlayers={result.DeletedPlayers}, kicked={result.KickedConnections}");
            return new AdminResetActionResponse(true, result, $"已重置账号角色数据（删除 {result.DeletedPlayers} 个角色，保留账号）");
        });

        app.MapDelete("/api/accounts/{id}", async (string id) =>
        {
            var account = await _accountStore.FindByIdentifierAsync(id);
            if (account is null)
                return AotJson.JsonResult(new AdminErrorResponse($"账号 '{id}' 不存在"), StatusCodes.Status404NotFound);

            var reset = _backups.ResetAccount(account.SdkUid);
            await _accountsCol.DeleteOneAsync(new BsonDocument("_id", account.SdkUid));
            _audit.Record("account-delete", account.SdkUid, $"deletedPlayers={reset.DeletedPlayers}, kicked={reset.KickedConnections}");
            return AotJson.JsonResult(new AdminAccountDeletedResponse(true, account.SdkUid, reset.DeletedPlayers, "账号及其角色已删除"));
        });
    }

    private void MapHotUpdate(WebApplication app)
    {
        app.MapGet("/api/hotupdate", () =>
        {
            var svc = _services.GetService<HotUpdateManifestService>();
            if (svc is not null)
            {
                var status = svc.GetStatus();
                var manifests = status.Entries
                    .Select(entry => new AdminHotUpdateManifestItem(
                        entry.CacheKey,
                        entry.Version,
                        _hotUpdateCatalog.PakKeys.Count,
                        entry.Source,
                        entry.FetchedAtUtc))
                    .ToArray();
                return Results.Ok(new AdminHotUpdateStatusResponse(
                    status.ProxyEnabled,
                    status.ProxyEnabled,
                    status.OfficialHotUpdateUrl ?? "",
                    status.OfficialHotUpdateUrl ?? "",
                    status.CacheTtlSeconds,
                    status.CacheDirectory,
                    status.HasUpstreamAuth,
                    status.HasUpstreamAuth,
                    status.HasUpstreamAuth,
                    _hotUpdateCatalog.Version,
                    manifests,
                    status.Entries));
            }

            return Results.Ok(new AdminHotUpdateStatusResponse(
                _dispatch.HotUpdateProxyEnabled,
                _dispatch.HotUpdateProxyEnabled,
                _dispatch.OfficialHotUpdateUrl,
                _dispatch.OfficialHotUpdateUrl,
                _dispatch.HotUpdateCacheTtlSeconds,
                _dispatch.HotUpdateCacheDirectory,
                false,
                false,
                false,
                _hotUpdateCatalog.Version,
                [],
                []));
        });

        app.MapPost("/api/hotupdate/refresh", () =>
        {
            var ok = _commands.RefreshHotUpdate("web");
            if (!ok)
                return AotJson.JsonResult(new AdminErrorResponse("HotUpdateManifestService 未启用"), StatusCodes.Status404NotFound);
            var svc = _services.GetRequiredService<HotUpdateManifestService>();
            return AotJson.JsonResult(new AdminHotUpdateActionResponse(true, svc.GetStatus(), "已刷新热更缓存"));
        });

        app.MapPost("/api/hotupdate/auth", async (HttpContext ctx) =>
        {
            var svc = _services.GetService<HotUpdateManifestService>();
            if (svc is null)
                return AotJson.JsonResult(new AdminErrorResponse("HotUpdateManifestService 未启用"), StatusCodes.Status404NotFound);

            var body = await ReadJsonObjectAsync(ctx);
            var heiToken = ReadString(body, "heiToken");
            var channelToken = ReadString(body, "channelToken");
            if (string.IsNullOrWhiteSpace(heiToken) || string.IsNullOrWhiteSpace(channelToken))
                throw new ArgumentException("heiToken 与 channelToken 不能为空");

            svc.SetUpstreamAuth(
                heiToken,
                channelToken,
                ReadString(body, "channelName"),
                ReadString(body, "appId"),
                ReadString(body, "authVer"));
            svc.InvalidateFreshness();
            _audit.Record("hotupdate-auth", "hotupdate", "已更新上游鉴权凭据");
            return AotJson.JsonResult(new AdminHotUpdateActionResponse(true, svc.GetStatus(), "上游鉴权已更新"));
        });
    }

    private void MapCapture(WebApplication app)
    {
        app.MapGet("/api/capture/records", async (int? limit, int? offset, string? route, string? outcome, string? id, CancellationToken ct) =>
        {
            var store = _services.GetService<CaptureStore>();
            var svc = _services.GetService<LysCaptureService>();
            if (store is null)
                return AotJson.JsonResult(new AdminCaptureRecordsResponse(false, [], []));

            if (!string.IsNullOrWhiteSpace(id))
            {
                var record = await store.GetAsync(id.Trim(), ct);
                return record is not null
                    ? AotJson.JsonResult(new AdminCaptureSingleRecordResponse(true, record))
                    : AotJson.JsonResult(new AdminErrorResponse("capture_not_found"), StatusCodes.Status404NotFound);
            }

            var records = await store.ListAsync(limit ?? 50, offset ?? 0, route, outcome, ct);
            return AotJson.JsonResult(new AdminCaptureRecordsResponse(true, svc?.GetRoutes() ?? [], records));
        });

        app.MapPost("/api/capture/send", async (HttpContext ctx) =>
        {
            var svc = _services.GetService<LysCaptureService>();
            if (svc is null)
                return AotJson.JsonResult(new AdminErrorResponse("抓包代理未启用"), StatusCodes.Status404NotFound);

            var body = await ReadJsonObjectAsync(ctx);
            var route = ReadString(body, "route") ?? throw new ArgumentException("缺少 route");
            var path = ReadString(body, "path") ?? "/";
            var method = (ReadString(body, "method") ?? "POST").ToUpperInvariant();
            var raw = ReadBool(body, "raw") ?? false;

            byte[] payloadBytes = [];
            if (body["body"] is JsonNode bodyNode)
            {
                var rawText = bodyNode is JsonValue jv && jv.TryGetValue<string>(out var s)
                    ? s
                    : bodyNode.ToJsonString();
                payloadBytes = Encoding.UTF8.GetBytes(rawText);
            }

            var headers = new List<CapturedHeader>
            {
                new("Content-Type", "application/json; charset=utf-8")
            };
            if (body["headers"] is JsonObject hdrObj)
            {
                foreach (var kv in hdrObj)
                {
                    if (kv.Value is not null)
                        headers.Add(new CapturedHeader(kv.Key, kv.Value.ToString()));
                }
            }

            var inbound = new CaptureInboundRequest
            {
                Method = method,
                Url = $"admin://capture/{route}/{path.TrimStart('/')}",
                PathAndQuery = path.StartsWith('/') ? path : "/" + path,
                Headers = headers,
                Body = payloadBytes
            };

            var res = await svc.ProxyAsync(route, inbound, raw, ctx.RequestAborted);
            var text = Encoding.UTF8.GetString(res.Body);
            _audit.Record("capture-send", route, $"{method} {path} -> {res.StatusCode}");
            return AotJson.JsonResult(new AdminCaptureSendResponse(
                res.StatusCode is >= 200 and < 300,
                res.CaptureId,
                res.StatusCode,
                res.ContentType,
                text));
        });

        app.MapDelete("/api/capture/records", async (CancellationToken ct) =>
        {
            var store = _services.GetService<CaptureStore>();
            if (store is null)
                return AotJson.JsonResult(new AdminErrorResponse("抓包代理未启用"), StatusCodes.Status404NotFound);

            await store.ClearAsync(ct);
            _audit.Record("capture-clear", "capture", "已清空抓包记录");
            return AotJson.JsonResult(new AdminCaptureClearResponse(true, true, "已清空抓包记录"));
        });
    }

    private void MapConsole(WebApplication app)
    {
        app.MapGet("/api/logs", (long? after, int? limit) =>
            AdminLog.Since(after ?? 0, limit ?? 300));

        app.MapGet("/api/commands", () => AdminCommands.Descriptors);

        app.MapPost("/api/command", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var line = ReadString(body, "command") ?? throw new ArgumentException("缺少 command");
            if (line.Length > 1000)
                throw new ArgumentException("命令过长");

            var (ok, output) = await _commands.ExecuteAsync(line, "web");
            if (ok)
                SpLogger.Info($"[Admin] {line} => {output}", "Admin");
            else
                SpLogger.Warn($"[Admin] {line} => {output}", "Admin");

            return new AdminCommandExecResponse(ok, output, output);
        });
    }

    private void MapCatalog(WebApplication app)
    {
        app.MapGet("/api/text-masks", () => _catalog.TextMasks);

        app.MapGet("/api/items", (string? q, int? limit) =>
            _catalog.SearchItems(q, limit ?? 100).Select(static i => new AdminItemView(
                i.Id, i.Name, i.Desc, i.Rare, i.Rare, i.HoldLimit, i.ShowType, i.ShowType, i.UseType)).ToArray());

        app.MapGet("/api/characters", () =>
            _catalog.Characters.Select(static c => new AdminCharacterView(
                c.Id, c.Id, c.Name, c.Title, c.RareType, c.RareType, c.ElementType, c.GenderType)).ToArray());

        app.MapGet("/api/protocols", (string? q, int? limit) =>
            _catalog.SearchProtocols(q, limit ?? 200));

        app.MapGet("/api/lookup/tables", () =>
            _catalog.ListTables());

        app.MapGet("/api/lookup/{table}", (string table, string? q, int? limit) =>
            _catalog.BrowseTable(table, q, limit ?? 100));
    }

    private void MapBackups(WebApplication app)
    {
        app.MapGet("/api/backups", () => _backups.List());

        app.MapPost("/api/backups", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var accountId = ReadString(body, "accountId");
            var summary = _backups.CreateBackup(accountId);
            _audit.Record("backup", accountId ?? "all", summary.Id);
            return new AdminBackupActionResponse(true, summary, $"已创建备份 {summary.Id}");
        });

        app.MapPost("/api/backups/restore", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var id = ReadString(body, "id") ?? throw new ArgumentException("缺少备份 ID");
            var result = _backups.RestoreBackup(id);
            _audit.Record("backup-restore", id, $"accounts={result.RestoredAccounts}, players={result.RestoredPlayers}, kicked={result.KickedConnections}");
            return new AdminRestoreActionResponse(true, result, $"已恢复备份 {id}");
        });

        app.MapPost("/api/backups/delete", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var id = ReadString(body, "id") ?? throw new ArgumentException("缺少备份 ID");
            var deleted = _backups.DeleteBackup(id);
            if (!deleted)
                return AotJson.JsonResult(new AdminErrorResponse($"备份 '{id}' 不存在"), StatusCodes.Status404NotFound);
            _audit.Record("backup-delete", id);
            return AotJson.JsonResult(new AdminDeleteBackupResponse(true, id, $"已删除备份 {id}"));
        });
    }

    private void MapSettings(WebApplication app)
    {
        app.MapGet("/api/settings", () => new AdminSettingsResponse(
            new AdminRuntimeSettingsDto(
                SpLogger.Options.Packets,
                SpLogger.Options.PacketWarnings,
                SpLogger.Options.PacketBodies,
                SpLogger.Options.PacketPing,
                SpLogger.Options.HttpRequests,
                _dispatch.AutoCreateAccount,
                _dispatch.HotUpdateProxyEnabled,
                _dispatch.HotUpdateCacheTtlSeconds),
            _options.ConfigPath,
            DescribeStartupConfig(),
            DescribeStartupConfig()));

        app.MapPost("/api/settings", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var logOpts = SpLogger.Options;
            var changes = new List<string>();

            void UpdateBool(string key, bool current, Action<bool> apply)
            {
                if (ReadBool(body, key) is bool val && val != current)
                {
                    apply(val);
                    changes.Add($"{key}: {current} -> {val}");
                }
            }

            UpdateBool("packets", logOpts.Packets, v => logOpts.Packets = v);
            UpdateBool("packetWarnings", logOpts.PacketWarnings, v => logOpts.PacketWarnings = v);
            UpdateBool("packetBodies", logOpts.PacketBodies, v => logOpts.PacketBodies = v);
            UpdateBool("packetPing", logOpts.PacketPing, v => logOpts.PacketPing = v);
            UpdateBool("httpRequests", logOpts.HttpRequests, v => logOpts.HttpRequests = v);
            UpdateBool("autoCreateAccount", _dispatch.AutoCreateAccount, v => _dispatch.AutoCreateAccount = v);
            UpdateBool("hotUpdateProxyEnabled", _dispatch.HotUpdateProxyEnabled, v => _dispatch.HotUpdateProxyEnabled = v);

            if (ReadInt(body, "hotUpdateCacheTtlSeconds") is int ttl)
            {
                var clamped = Math.Clamp(ttl, 0, 86400);
                if (clamped != _dispatch.HotUpdateCacheTtlSeconds)
                {
                    changes.Add($"hotUpdateCacheTtlSeconds: {_dispatch.HotUpdateCacheTtlSeconds} -> {clamped}");
                    _dispatch.HotUpdateCacheTtlSeconds = clamped;
                }
            }

            var persisted = false;
            if (!string.IsNullOrWhiteSpace(_options.ConfigPath))
            {
                persisted = MergeSettingsToConfigFile(_options.ConfigPath, logOpts, _dispatch);
            }

            var detail = changes.Count == 0 ? "无变化" : string.Join("; ", changes);
            _audit.Record("settings", persisted ? _options.ConfigPath : "memory", detail);
            return new AdminSettingsSaveResponse(true, persisted, persisted ? "设置已保存并生效" : "设置已实时生效（未配置 ConfigPath）");
        });
    }

    private void MapAudit(WebApplication app)
    {
        app.MapGet("/api/audit", (int? limit) => _audit.Recent(limit ?? 200));
    }

    private void MapActivities(WebApplication app)
    {
        app.MapGet("/api/activities", () =>
        {
            var svc = _services.GetService<ActivityScheduleService>()
                ?? _services.GetService<GameplayService>()?.ActivitySchedule
                ?? throw new InvalidOperationException("活动排期服务未启用");
            return Results.Ok(svc.Snapshot());
        });

        app.MapPost("/api/activities", async (HttpContext ctx) =>
        {
            var svc = _services.GetService<ActivityScheduleService>()
                ?? _services.GetService<GameplayService>()?.ActivitySchedule
                ?? throw new InvalidOperationException("活动排期服务未启用");
            var body = await ReadJsonObjectAsync(ctx);
            var revision = ReadLong(body, "revision") ?? throw new ArgumentException("缺少 revision");
            var changes = ParseScheduleChanges(body, id =>
            {
                var cur = svc.Snapshot().Activities.FirstOrDefault(a => a.Id == id)
                    ?? throw new ArgumentException($"未知活动 ID：{id}");
                return (cur.Enabled, cur.StartTime, cur.EndTime);
            });

            var (view, summaries) = svc.Save(new ScheduleEditRequest(revision, changes));
            var pushed = await PushActivityUpdatesAsync(ctx.RequestAborted);
            _audit.Record("activity-schedule", $"{changes.Count} items (rev {view.Revision}, pushed={pushed})",
                string.Join("; ", summaries));
            return Results.Ok(new AdminActivitySaveResponse(view.Revision, view.Now, view.Activities, pushed));
        });
    }

    private void MapGacha(WebApplication app)
    {
        app.MapGet("/api/gacha", () =>
        {
            var svc = _services.GetService<GachaScheduleService>()
                ?? _services.GetService<GameplayService>()?.GachaSchedule
                ?? throw new InvalidOperationException("卡池排期服务未启用");
            return Results.Ok(svc.Snapshot());
        });

        app.MapPost("/api/gacha", async (HttpContext ctx) =>
        {
            var svc = _services.GetService<GachaScheduleService>()
                ?? _services.GetService<GameplayService>()?.GachaSchedule
                ?? throw new InvalidOperationException("卡池排期服务未启用");
            var body = await ReadJsonObjectAsync(ctx);
            var revision = ReadLong(body, "revision") ?? throw new ArgumentException("缺少 revision");
            var changes = ParseScheduleChanges(body, id =>
            {
                var cur = svc.Snapshot().Pools.FirstOrDefault(p => p.Id == id)
                    ?? throw new ArgumentException($"未知卡池 ID：{id}");
                return (cur.Enabled, cur.StartTime, cur.EndTime);
            });

            var (view, summaries) = svc.Save(new ScheduleEditRequest(revision, changes));
            var pushed = await PushGachaUpdatesAsync(ctx.RequestAborted);
            _audit.Record("gacha-schedule", $"{changes.Count} items (rev {view.Revision}, pushed={pushed})",
                string.Join("; ", summaries));
            return Results.Ok(new AdminGachaSaveResponse(view.Revision, view.Now, view.Pools, pushed));
        });
    }

    private static List<ScheduleChange> ParseScheduleChanges(
        JsonObject body,
        Func<uint, (bool Enabled, uint StartTime, uint EndTime)> getCurrent)
    {
        var list = new List<ScheduleChange>();
        if (body["changes"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is not JsonObject item)
                    throw new ArgumentException("changes 元素必须为对象");
                var id = ReadUInt(item, "id") ?? throw new ArgumentException("缺少 id");
                var reset = ReadBool(item, "reset") ?? false;
                var enabled = ReadBool(item, "enabled") ?? false;
                var startTime = ReadUInt(item, "startTime") ?? 0u;
                var endTime = ReadUInt(item, "endTime") ?? 0u;
                list.Add(new ScheduleChange(id, enabled, startTime, endTime, reset));
            }
            return list;
        }

        if (ReadUInt(body, "id") is uint singleId)
        {
            var cur = getCurrent(singleId);
            var reset = ReadBool(body, "reset") ?? false;
            var enabled = ReadBool(body, "enabled") ?? cur.Enabled;
            var startTime = ReadUInt(body, "startTime") ?? cur.StartTime;
            var endTime = ReadUInt(body, "endTime") ?? cur.EndTime;
            list.Add(new ScheduleChange(singleId, enabled, startTime, endTime, reset));
            return list;
        }

        throw new ArgumentException("缺少 changes 或 id");
    }

    private async Task<int> PushActivityUpdatesAsync(CancellationToken ct)
    {
        if (_connections is null) return 0;
        var gameplay = _services.GetService<GameplayService>();
        if (gameplay is null) return 0;

        var pushed = 0;
        foreach (var conn in _connections.Snapshot())
        {
            var player = conn.Session.Player;
            if (player is null) continue;
            try
            {
                var (_, state) = _gameplayStore.LoadGameplay(player.Id);
                if (state is null) continue;
                var ntf = new SC_Activity_List_Ntf { ActivityList = gameplay.Activities.BuildActivityList(state) };
                if (await conn.TrySendPushAsync(Cmd.ScActivityListNtf, ntf, "SC_Activity_List_Ntf", ct))
                    pushed++;
            }
            catch (Exception ex)
            {
                SpLogger.Warn($"Failed to push SC_Activity_List_Ntf to role {player.Id}: {ex.Message}", "Admin");
            }
        }
        return pushed;
    }

    private async Task<int> PushGachaUpdatesAsync(CancellationToken ct)
    {
        if (_connections is null) return 0;
        var gameplay = _services.GetService<GameplayService>();
        if (gameplay is null) return 0;

        var pushed = 0;
        foreach (var conn in _connections.Snapshot())
        {
            var player = conn.Session.Player;
            if (player is null) continue;
            try
            {
                var (_, state) = _gameplayStore.LoadGameplay(player.Id);
                if (state is null || !state.Characters.GuideDrawn) continue;
                var ntf = gameplay.Gacha.BuildPoolInfoResponse(state);
                if (await conn.TrySendPushAsync(Cmd.ScGetPoolInfoAck, ntf, "SC_Get_Pool_Info_Ack", ct))
                    pushed++;
            }
            catch (Exception ex)
            {
                SpLogger.Warn($"Failed to push SC_Get_Pool_Info_Ack to role {player.Id}: {ex.Message}", "Admin");
            }
        }
        return pushed;
    }

    private void MapReplay(WebApplication app)
    {
        var reportPath = Path.Combine(_options.DataDirectory, "last-replay-report.html");

        app.MapGet("/api/replay/files", () =>
        {
            var roots = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "cache", "capture"),
                @"F:\SilverPalaceLauncherCN\Silver Palace\SilverPS\captures\official\packets",
                @"F:\SilverPalaceLauncherCN\Silver Palace\SilverPS\captures\test\packets"
            };
            var files = new List<AdminReplayFileItem>();
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    var fi = new FileInfo(file);
                    if (fi.Length == 0) continue;
                    files.Add(new AdminReplayFileItem(
                        fi.FullName,
                        fi.Name,
                        fi.Length,
                        fi.LastWriteTimeUtc));
                }
            }
            return Results.Ok(new AdminReplayFilesResponse(files.ToArray(), File.Exists(reportPath)));
        });

        app.MapPost("/api/replay/run", async (HttpContext ctx) =>
        {
            var body = await ReadJsonObjectAsync(ctx);
            var path = ReadString(body, "path")?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return AotJson.JsonResult(new AdminErrorResponse($"找不到抓包文件: {path}"), StatusCodes.Status400BadRequest);

            var seed = ReadBool(body, "seed") ?? true;
            var strictMissing = ReadBool(body, "strictMissing") ?? false;
            var maxTx = ReadInt(body, "maxTx") ?? 0;

            var dbName = $"sp_replay_{Guid.NewGuid():N}";
            var db = _mongo.Database.Client.GetDatabase(dbName);
            try
            {
                var options = new SilverPalace.Diagnostics.Replay.ReplayOptions
                {
                    SeedState = seed,
                    StrictMissing = strictMissing,
                    MaxTransactions = Math.Max(0, maxTx)
                };
                var report = await SilverPalace.Diagnostics.Replay.ReplayRunner.ExecuteCaptureAsync(
                    path, _resourceCatalog, _hotUpdateCatalog, db, options);
                SilverPalace.Diagnostics.Replay.ReplayHtmlReport.Write(reportPath, [report]);
                _audit.Record("replay", report.CaptureName,
                    $"PASS={report.PassCount} WARN={report.WarnCount} MISSING={report.MissingCount} FAIL={report.FailCount}");

                return AotJson.JsonResult(new AdminReplayRunResponse(
                    report.CaptureName,
                    report.TotalTransactions,
                    report.PassCount,
                    report.WarnCount,
                    report.MissingCount,
                    report.FailCount,
                    report.ElapsedMs,
                    report.Seed,
                    report.CommandStats,
                    report.Results
                        .Where(r => r.Verdict != SilverPalace.Diagnostics.Replay.ReplayVerdict.Pass)
                        .Take(150)
                        .Select(r => new AdminReplayDiffItem(
                            r.TxIndex,
                            r.RequestCmdId,
                            r.RequestCmdName,
                            r.Verdict.ToString(),
                            r.ExpectedReplyCmdId,
                            r.ActualReplyCmdId,
                            r.ExpectedResultCode,
                            r.ActualResultCode,
                            r.Summary,
                            r.ExpectedJson,
                            r.ActualJson))
                        .ToArray(),
                    true));
            }
            finally
            {
                try { _mongo.Database.Client.DropDatabase(dbName); } catch { }
            }
        });

        app.MapGet("/api/replay/report", () =>
            File.Exists(reportPath)
                ? Results.File(reportPath, "text/html; charset=utf-8", "replay-report.html")
                : AotJson.JsonResult(new AdminErrorResponse("尚未生成回放对比报告"), StatusCodes.Status404NotFound));
    }

    private AdminConfigEntry[] DescribeStartupConfig() =>
    [
        new("网络", "Admin.Port", _options.Port.ToString()),
        new("网络", "Dispatch.Port", _options.DispatchPort.ToString()),
        new("网络", "SilverNet.Port", (_options.TcpPort > 0 ? _options.TcpPort : _dispatch.SilverPort).ToString()),
        new("Dispatch", "ServerId / WorldId", $"{_dispatch.ServerId} / {_dispatch.WorldId}"),
        new("Dispatch", "ServerName", $"{_dispatch.ServerName} ({_dispatch.DisplayServerName})"),
        new("Dispatch", "Branch / Tag / Env", $"{_dispatch.Branch} / {_dispatch.Tag} / {_dispatch.EnvName}"),
        new("Dispatch", "OfficialHotUpdateUrl", _dispatch.OfficialHotUpdateUrl),
        new("Dispatch", "CubeKey", MaskSecret(_dispatch.CubeKey)),
        new("Dispatch", "OfficialHotUpdateHeiToken", MaskSecret(_dispatch.OfficialHotUpdateHeiToken)),
        new("Dispatch", "OfficialHotUpdateChannelToken", MaskSecret(_dispatch.OfficialHotUpdateChannelToken)),
        new("数据库", "Mongo.Database", _mongo.Database.DatabaseNamespace.DatabaseName),
        new("数据库", "Mongo.Mode", _mongo.IsLocal ? "本地便携 MongoDB" : "外部 MongoDB"),
        new("资源", "Snapshot.Version", _resourceCatalog.Version),
        new("资源", "Snapshot.Tables", _resourceCatalog.TableCount.ToString()),
        new("资源", "Snapshot.Commands", _resourceCatalog.Commands.Count.ToString()),
        new("管理后台", "Admin.DataDirectory", _options.DataDirectory),
        new("管理后台", "Admin.ConfigPath", _options.ConfigPath)
    ];

    private static bool MergeSettingsToConfigFile(string configPath, LogOptions logOpts, DispatchOptions dispatch)
    {
        var full = Path.GetFullPath(configPath);
        JsonObject root;
        if (File.Exists(full))
        {
            var raw = File.ReadAllText(full, Encoding.UTF8);
            root = JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
        }
        else
        {
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            root = new JsonObject();
        }

        if (root["LogOptions"] is not JsonObject logNode)
        {
            logNode = new JsonObject();
            root["LogOptions"] = logNode;
        }
        logNode["Packets"] = logOpts.Packets;
        logNode["PacketWarnings"] = logOpts.PacketWarnings;
        logNode["PacketBodies"] = logOpts.PacketBodies;
        logNode["PacketPing"] = logOpts.PacketPing;
        logNode["HttpRequests"] = logOpts.HttpRequests;

        if (root["Dispatch"] is not JsonObject dispatchNode)
        {
            dispatchNode = new JsonObject();
            root["Dispatch"] = dispatchNode;
        }
        dispatchNode["AutoCreateAccount"] = dispatch.AutoCreateAccount;
        dispatchNode["HotUpdateProxyEnabled"] = dispatch.HotUpdateProxyEnabled;
        dispatchNode["HotUpdateCacheTtlSeconds"] = dispatch.HotUpdateCacheTtlSeconds;

        var serialized = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var temp = full + ".tmp";
        File.WriteAllText(temp, serialized, new UTF8Encoding(false));
        File.Move(temp, full, overwrite: true);
        return true;
    }

    private static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject();
        return JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Expected a JSON object");
    }

    private static Task WriteJsonAsync<T>(HttpResponse response, T payload)
    {
        response.ContentType = "application/json; charset=utf-8";
        return AotJson.SerializeAsync(response.Body, payload, AotJson.Camel);
    }

    private static string? ReadString(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool? ReadBool(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static int? ReadInt(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    private static uint? ReadUInt(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<uint>(out var u)) return u;
        if (v.TryGetValue<long>(out var l) && l >= 0 && l <= uint.MaxValue) return (uint)l;
        if (v.TryGetValue<string>(out var s) && uint.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    private static long? ReadLong(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<string>(out var s) && long.TryParse(s, out var parsed)) return parsed;
        return null;
    }

    private static string? OptionalString(BsonDocument doc, string key) =>
        doc.TryGetValue(key, out var val) && val.IsString ? val.AsString : null;

    private static string MaskPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return "";
        var digits = phone.Trim();
        var dash = digits.IndexOf('-');
        if (dash >= 0 && dash + 1 < digits.Length) digits = digits[(dash + 1)..];
        return digits.Length < 7 ? digits : $"{digits[..3]}****{digits[^4..]}";
    }

    private static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "";
        var trimmed = email.Trim();
        var at = trimmed.IndexOf('@');
        if (at <= 0) return trimmed;
        var local = trimmed[..at];
        return $"{(local.Length <= 2 ? local[..1] : local[..2])}****{trimmed[at..]}";
    }

    private static string MaskSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "（未配置）";
        if (value.Length <= 8) return "****";
        return $"{value[..4]}****{value[^4..]}";
    }
}
