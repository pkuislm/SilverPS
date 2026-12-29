using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game;
using SilverPalace.Game.Inventory;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace.Http;

public static class DevelopmentApi
{
    public static void MapDevelopmentApi(this WebApplication app, ResourceCatalog catalog)
    {
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/dev") &&
                !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) &&
                request.Headers["X-Palace-Dev"] != "1")
            {
                await AotJson.JsonResult(new ApiErrorResponse("dev_header_required"), StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            try { await next(context); }
            catch (Exception error) when (error is MongoDB.Driver.MongoException or TimeoutException)
            {
                app.Logger.LogError("Player database unavailable ({ErrorType})", error.GetType().Name);
                await AotJson.JsonResult(new ApiErrorResponse("storage_unavailable"), StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
            }
            catch (RuleViolation error)
            {
                var status = error.Code switch
                {
                    "busy" => 429, "stopping" => 503,
                    "unknown_item" or "missing_player" => 404,
                    "stale_session" or "stale_sequence" or "revision_conflict" or "operation_conflict" => 409,
                    _ => 400
                };
                await AotJson.JsonResult(new ApiErrorResponse(error.Code), status).ExecuteAsync(context);
            }
        });
        app.MapGet("/health", (WorldSessions world, IServiceProvider services) => new DevHealthResponse(
            catalog.Version, catalog.Coverage, catalog.ContentHash, catalog.TableCount,
            catalog.Tables.IsLoaded(TableNames.Items) ? (int?)catalog.Tables.Rows<P_ItemTable>().Count : null,
            catalog.MessageCount, catalog.Commands.Count,
            world.Count, "Protobuf", "MongoDB",
            services.GetService<LysKeyRing>()?.ServerPublicKeyBase64));
        app.MapGet("/catalog/tables", (ITableManager tables) => new DevTablesResponse(tables.PreloadNames, tables.LoadedNames));
        app.MapGet("/catalog/tables/{name}", (string name, ITableManager tables) =>
            tables.TryGet(name, out var table)
                ? AotJson.JsonResult(new DevTableDetailResponse(table.Name, table.Path, table.Rows.Count, table.Columns))
                : AotJson.JsonResult(new ApiErrorResponse("unknown_table"), StatusCodes.Status404NotFound));
        app.MapGet("/catalog/commands/{id:int}", (int id) =>
            catalog.Commands.TryGetValue(id, out var command)
                ? AotJson.JsonResult(command)
                : AotJson.JsonResult(new ApiErrorResponse("unknown_command"), StatusCodes.Status404NotFound));
        app.MapGet("/catalog/items/{id}", (uint id, ITableManager tables) =>
            tables.TryGet<P_ItemTable>(id, out var item)
                ? AotJson.JsonResult(new DevItemResponse(item.ID, item.Rare, item.HoldLimit))
                : AotJson.JsonResult(new ApiErrorResponse("unknown_item"), StatusCodes.Status404NotFound));

        app.MapGet("/dev/lys", (LysKeyRing keyRing) => Results.Ok(new DevLysInfoResponse(
            keyRing.ServerPublicKeyBase64,
            [
                LysCryptoConstants.AccountService,
                LysCryptoConstants.PaymentService,
                LysCryptoConstants.ClientSupportService,
                LysCryptoConstants.LaunchService
            ])));

        var hotUpdate = app.MapGroup("/dev/hotupdate");
        hotUpdate.MapGet("", (IServiceProvider services) =>
        {
            var svc = services.GetService<HotUpdateManifestService>();
            return svc is null
                ? AotJson.JsonResult(new ApiErrorResponse("hotupdate_service_unavailable"), StatusCodes.Status404NotFound)
                : AotJson.JsonResult(svc.GetStatus());
        });
        hotUpdate.MapPost("/auth", (HotUpdateAuthRequest req, IServiceProvider services) =>
        {
            var svc = services.GetService<HotUpdateManifestService>();
            if (svc is null) return AotJson.JsonResult(new ApiErrorResponse("hotupdate_service_unavailable"), StatusCodes.Status404NotFound);
            if (string.IsNullOrWhiteSpace(req.HeiToken) || string.IsNullOrWhiteSpace(req.ChannelToken))
                return AotJson.JsonResult(new ApiErrorResponse("missing_tokens"), StatusCodes.Status400BadRequest);
            svc.SetUpstreamAuth(req.HeiToken, req.ChannelToken, req.ChannelName, req.AppId, req.AuthVer);
            svc.InvalidateFreshness();
            return AotJson.JsonResult(svc.GetStatus());
        });
        hotUpdate.MapPost("/refresh", (IServiceProvider services) =>
        {
            var svc = services.GetService<HotUpdateManifestService>();
            if (svc is null) return AotJson.JsonResult(new ApiErrorResponse("hotupdate_service_unavailable"), StatusCodes.Status404NotFound);
            svc.InvalidateFreshness();
            return AotJson.JsonResult(svc.GetStatus());
        });

        var accounts = app.MapGroup("/dev/accounts");
        accounts.MapGet("", async (IAccountStore store, int? limit) =>
        {
            var list = await store.ListAsync(limit ?? 100);
            var items = list.Select(static a => new DevAccountItem(
                a.SdkUid, a.PassportId, a.ChannelUid, a.GetMaskedPhone(), a.GetMaskedEmail(),
                a.Udid, a.ChannelName, a.Platform, a.Nickname, a.IsGuest, a.BanEndTime, a.BanReason, a.UpdatedAtMs)).ToArray();
            return Results.Ok(items);
        });
        accounts.MapGet("/{id}", async (string id, IAccountStore store, IRoleStore roles) =>
        {
            var account = await store.FindByIdentifierAsync(id);
            if (account is null) return AotJson.JsonResult(new ApiErrorResponse("unknown_account"), StatusCodes.Status404NotFound);
            var role = await roles.FindRoleSummaryAsync([account.SdkUid, account.ChannelUid, account.Udid ?? ""]);
            return AotJson.JsonResult(new DevAccountDetailResponse(
                account.SdkUid, account.PassportId, account.ChannelUid, account.GetMaskedPhone(),
                account.GetMaskedEmail(), account.Udid, account.ChannelName, account.Platform,
                account.Nickname, account.IsGuest, account.BanEndTime, account.BanReason, account.UpdatedAtMs,
                role));
        });
        accounts.MapPost("", async (CreateAccountRequest req, IAccountStore store) =>
        {
            var created = await store.CreateAccountAsync(req.Phone, req.Email, req.Password, req.Udid,
                string.IsNullOrWhiteSpace(req.ChannelName) ? "mobile" : req.ChannelName.Trim());
            return Results.Ok(new DevAccountCreatedResponse(
                created.SdkUid, created.PassportId, created.ChannelUid, created.HeiToken, created.ChannelToken,
                created.TokenExpireAtMs, created.GetMaskedPhone(), created.GetMaskedEmail()));
        });
        accounts.MapPost("/{id}/ban", async (string id, BanAccountRequest req, IAccountStore store) =>
        {
            var updated = await store.SetBanAsync(id, req.BanEndTime, req.Reason);
            return updated is null
                ? AotJson.JsonResult(new ApiErrorResponse("unknown_account"), StatusCodes.Status404NotFound)
                : AotJson.JsonResult(new DevAccountBanResponse(updated.SdkUid, updated.BanEndTime, updated.BanReason));
        });

        var players = app.MapGroup("/dev/players/{id:long}");
        players.MapGet("", (long id, PlayerService service) => service.Inspect(id));
        players.MapPost("/join", (long id, PlayerService service) => service.Join(id));
        players.MapPost("/move", (long id, PositionUpdate update, PlayerService service) => service.Move(id, update));
        players.MapPost("/inventory", (long id, InventoryChange change, PlayerService service) =>
            service.AdjustInventory(id, change));
        players.MapDelete("/sessions/{sessionId:guid}", (long id, Guid sessionId, PlayerService service) =>
            service.Leave(id, sessionId));
    }
}
