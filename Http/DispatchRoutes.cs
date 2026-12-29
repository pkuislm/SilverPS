using SilverPalace.Http.Routes.Directory;
using SilverPalace.Http.Routes.Passport;
using SilverPalace.Http.Routes.Payment;
using SilverPalace.Http.Routes.Support;

namespace SilverPalace.Http;

public static class DispatchRoutes
{
    public static void MapDispatchRoutes(this WebApplication app)
    {
        // Passport / Account APIs (Lys-Service: app)
        app.MapPost("/v3/api/v3/fetchCurrentToken", FetchCurrentTokenRoute.Handle);
        app.MapPost("/api/v3/fetchCurrentToken", FetchCurrentTokenRoute.Handle);
        app.MapPost("/v3/api/v3/passport/role/query", RoleQueryRoute.Handle);
        app.MapPost("/api/v3/passport/role/query", RoleQueryRoute.Handle);
        app.MapPost("/v3/api/v3/passport/identity-token/issue", IdentityTokenRoute.Handle);
        app.MapPost("/api/v3/passport/identity-token/issue", IdentityTokenRoute.Handle);
        app.MapPost("/v3/api/passport/relations", RelationsRoute.Handle);
        app.MapPost("/api/passport/relations", RelationsRoute.Handle);

        app.MapPost("/v3/api/v3/safeLogin", PassportAuthRoutes.SafeLogin);
        app.MapPost("/api/v3/safeLogin", PassportAuthRoutes.SafeLogin);
        app.MapPost("/v3/api/v3/historicalSafeLogin", PassportAuthRoutes.SafeLogin);
        app.MapPost("/api/v3/historicalSafeLogin", PassportAuthRoutes.SafeLogin);
        app.MapPost("/v3/api/v3/generateRefreshToken", PassportAuthRoutes.GenerateRefreshToken);
        app.MapPost("/api/v3/generateRefreshToken", PassportAuthRoutes.GenerateRefreshToken);
        app.MapPost("/v3/api/v3/getLoginState", PassportAuthRoutes.GetLoginState);
        app.MapPost("/api/v3/getLoginState", PassportAuthRoutes.GetLoginState);
        app.MapPost("/v3/api/v3/register", PassportAuthRoutes.Register);
        app.MapPost("/api/v3/register", PassportAuthRoutes.Register);
        app.MapPost("/v3/api/v3/resetPasswd", PassportAuthRoutes.ResetPassword);
        app.MapPost("/api/v3/resetPasswd", PassportAuthRoutes.ResetPassword);
        app.MapPost("/v3/api/v3/safeCode", PassportAuthRoutes.SendCode);
        app.MapPost("/api/v3/safeCode", PassportAuthRoutes.SendCode);
        app.MapPost("/v3/api/v3/mailCode", PassportAuthRoutes.SendCode);
        app.MapPost("/api/v3/mailCode", PassportAuthRoutes.SendCode);
        app.MapPost("/v3/api/v3/passport/authorize", PassportAuthRoutes.Authorize);
        app.MapPost("/api/v3/passport/authorize", PassportAuthRoutes.Authorize);
        app.MapPost("/v3/api/v3/risk/checkAccount", PassportAuthRoutes.RiskCheckAccount);
        app.MapPost("/api/v3/risk/checkAccount", PassportAuthRoutes.RiskCheckAccount);
        app.MapPost("/v3/api/v3/risk/bindDevice", PassportAuthRoutes.RiskBindDevice);
        app.MapPost("/api/v3/risk/bindDevice", PassportAuthRoutes.RiskBindDevice);
        app.MapPost("/v3/api/passport-marketing-sub/query", PassportAuthRoutes.MarketingQuery);
        app.MapPost("/api/passport-marketing-sub/query", PassportAuthRoutes.MarketingQuery);
        app.MapPost("/v3/api/passport-marketing-sub/enable",
            (HttpContext ctx, Services.LysKeyRing k, Database.IAccountStore a) =>
                PassportAuthRoutes.MarketingSet(ctx, k, a, true));
        app.MapPost("/api/passport-marketing-sub/enable",
            (HttpContext ctx, Services.LysKeyRing k, Database.IAccountStore a) =>
                PassportAuthRoutes.MarketingSet(ctx, k, a, true));
        app.MapPost("/v3/api/passport-marketing-sub/disable",
            (HttpContext ctx, Services.LysKeyRing k, Database.IAccountStore a) =>
                PassportAuthRoutes.MarketingSet(ctx, k, a, false));
        app.MapPost("/api/passport-marketing-sub/disable",
            (HttpContext ctx, Services.LysKeyRing k, Database.IAccountStore a) =>
                PassportAuthRoutes.MarketingSet(ctx, k, a, false));
        app.MapPost("/v3/api/cdn/auth/getSignedUrl", PassportAuthRoutes.GetSignedUrl);
        app.MapPost("/api/cdn/auth/getSignedUrl", PassportAuthRoutes.GetSignedUrl);

        // Directory / Bootstrap / HotUpdate / Notice
        app.MapGet("/server_info", (HttpContext ctx, Database.IAccountStore a, DispatchOptions o, TimeProvider t) =>
            ServerInfoRoute.Handle(ctx, a, o, t));
        app.MapGet("/{branch}/{env}/server_info",
            (HttpContext ctx, Database.IAccountStore a, DispatchOptions o, TimeProvider t, string branch, string env) =>
                ServerInfoRoute.Handle(ctx, a, o, t, branch, env));
        app.MapGet("/query_client_url", ClientUrlRoutes.QueryClientUrl);
        app.MapGet("/{branch}/{env}/query_client_url", ClientUrlRoutes.QueryClientUrl);
        app.MapGet("/query_quality_device", ClientUrlRoutes.QueryQualityDevice);
        app.MapGet("/{branch}/{env}/query_quality_device", ClientUrlRoutes.QueryQualityDevice);
        app.MapGet("/queryversionres",
            (HttpContext ctx, Services.HotUpdateManifestService h, Database.IAccountStore a) =>
                ClientUrlRoutes.QueryVersionRes(ctx, h, a));
        app.MapGet("/{branch}/{env}/queryversionres",
            (HttpContext ctx, Services.HotUpdateManifestService h, Database.IAccountStore a, string branch, string env) =>
                ClientUrlRoutes.QueryVersionRes(ctx, h, a, branch, env));
        app.MapGet("/{branch:regex(^\\d+\\.\\d+$)}/{env}", ClientUrlRoutes.Notices);
        app.MapMethods("/gacha/redirect", ["GET", "POST"], ClientUrlRoutes.GachaRedirect);

        // Payment APIs (Lys-Service: payment-app)
        app.MapPost("/apiv3/game/client/queryAllProducts", QueryAllProductsRoute.Handle);
        app.MapPost("/apiv3/payment-v2/safe-init3", PaymentOrderRoutes.InitOrder);
        app.MapPost("/apiv3/payment-v2/safe-init2", PaymentOrderRoutes.InitOrder);
        app.MapPost("/apiv3/payment-v2/pay", PaymentOrderRoutes.PayOrder);
        app.MapPost("/apiv3/service-v2/order/check", PaymentOrderRoutes.CheckOrders);
        app.MapPost("/apiv3/service-v2/order/token", PaymentOrderRoutes.RefreshOrderToken);
        app.MapPost("/apiv3/payment-v2/{action}", PaymentOrderRoutes.ActionPost);
        app.MapGet("/apiv3/payment/{action}", PaymentOrderRoutes.ActionGet);

        // Client Support / Launcher / Compliance / Telemetry
        app.MapPost("/api/v3/localization/getCurrentVersion", SupportRoutes.LocalizationCurrentVersion);
        app.MapPost("/api/dynamicDcConfig/getDynamicDcConfig", SupportRoutes.DynamicDcConfig);
        app.MapMethods("/api/ip/getGeoIpInfoForClient", ["GET", "POST"], SupportRoutes.GeoIp);

        app.MapPost("/api/v2/launch/getGameDataV7", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/launch/checkUpdate", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/launch/getLaunchChangelog", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/launch/getMainPackageManifestV7", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/localization/getCurrentVersion", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/template/getCurrentVersionV2", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/gpu/check", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/clientLog/uploadToken", SupportRoutes.LaunchStub);
        app.MapPost("/api/v2/clientLog/uploadComplete", SupportRoutes.LaunchStub);

        foreach (var resource in new[]
                 { "statuses", "realnames", "relations", "share_realnames", "heartbeats", "geoips", "payments" })
        {
            var captured = resource;
            app.MapMethods($"/api/v1/{captured}", ["GET", "POST"],
                (HttpContext ctx, DispatchOptions o, TimeProvider t) => SupportRoutes.CubeGateway(ctx, o, t, captured));
        }
        app.MapMethods("/api/v1/public/data", ["GET", "POST"],
            (HttpContext ctx, DispatchOptions o, TimeProvider t) => SupportRoutes.CubeGateway(ctx, o, t, "public/data"));
        app.MapMethods("/datarouter/api/v1/public/data", ["GET", "POST"],
            (HttpContext ctx, DispatchOptions o, TimeProvider t) => SupportRoutes.CubeGateway(ctx, o, t, "public/data"));

        app.MapPost("/collect", SupportRoutes.Collect);
        app.MapPost("/logservice/v4", SupportRoutes.LogService);
        app.MapPost("/crash/crashreport/v2", SupportRoutes.CrashReport);
        app.MapPost("/api/download-stats/upload", SupportRoutes.LogService);
    }
}
