using System.Text.Json;
using SilverPalace.Database;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Serialization;

namespace SilverPalace.Http.Routes.Passport;

public sealed class PassportAuthRoutes : LysRouteBase
{
    public static Task SafeLogin(
        HttpContext context, LysKeyRing keyRing, IAccountStore accounts, DispatchOptions options, TimeProvider clock) =>
        LoginCore(context, keyRing, accounts, options, clock, isRegister: false);

    public static Task Register(
        HttpContext context, LysKeyRing keyRing, IAccountStore accounts, DispatchOptions options, TimeProvider clock) =>
        LoginCore(context, keyRing, accounts, options, clock, isRegister: true);

    private static Task LoginCore(
        HttpContext context, LysKeyRing keyRing, IAccountStore accounts, DispatchOptions options, TimeProvider clock,
        bool isRegister) =>
        ExecuteLysAsync<SafeLoginRequest, FetchCurrentTokenResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var (account, error) = await accounts.LoginOrRegisterAsync(
                    new PassportLoginRequest(
                        Account: req.Account ?? req.ChannelUid,
                        Phone: req.Phone,
                        Email: req.Email,
                        Password: req.Password ?? req.Passwd,
                        VerifyCode: req.VerifyCode ?? req.Code ?? req.SafeCode,
                        Udid: req.Udid,
                        ChannelName: req.ChannelName,
                        SubChannelName: req.SubChannelName,
                        Platform: req.Platform,
                        IsRegister: isRegister),
                    options.AutoCreateAccount);

                if (account is null)
                    throw new LysApiException(1001, error ?? "LOGIN_FAILED");

                return FetchCurrentTokenRoute.BuildResponse(account, options, clock, type: "login", req.Platform, req.SubChannelName);
            });

    public static Task ResetPassword(HttpContext context, LysKeyRing keyRing, IAccountStore accounts) =>
        ExecuteLysAsync<SafeLoginRequest, ResetPasswordResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var identifier = req.Account ?? req.Phone ?? req.Email ?? "";
                var newPassword = req.Password ?? req.Passwd ?? "";
                var ok = !string.IsNullOrWhiteSpace(identifier) && !string.IsNullOrWhiteSpace(newPassword) &&
                         await accounts.ResetPasswordAsync(identifier, newPassword);
                return new ResetPasswordResponse(ok ? 0 : 1, ok ? "SUCCESS" : "ACCOUNT_NOT_FOUND");
            });

    public static Task SendCode(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<SafeCodeRequest, SafeCodeResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            (_, _) => Task.FromResult(new SafeCodeResponse { CoolDownSeconds = 60, CodeLength = 0 }));

    public static Task GenerateRefreshToken(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<QrRefreshTokenRequest, QrRefreshTokenResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            (_, _) => Task.FromResult(new QrRefreshTokenResponse(Guid.NewGuid().ToString("N"))));

    public static Task GetLoginState(
        HttpContext context, LysKeyRing keyRing, IAccountStore accounts, DispatchOptions options, TimeProvider clock) =>
        ExecuteLysAsync<QrRefreshTokenRequest, JsonElement>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.FetchOrCreateTokenSessionAsync(
                    new TokenSessionRequest(
                        null, null, req.Udid, req.ChannelName ?? "qrcode", req.SubChannelName, req.Platform),
                    options.AutoCreateAccount);

                if (account is null)
                    return AotJson.SerializeToElement(new LoginStatePendingResponse(0), CamelJson);

                var resp = FetchCurrentTokenRoute.BuildResponse(account, options, clock, type: "qrcode", req.Platform);
                return AotJson.SerializeToElement(new LoginStateSuccessResponse(
                    1, resp.LoginStatus, resp.ChannelUid, resp.ChannelToken, resp.IdToken,
                    resp.HeiToken, resp.ExpireTime, resp.SdkUid, resp.ServerId, resp.SubChannelName,
                    resp.Platform, resp.PassportId, resp.IdentityType, resp.PrivacyAgreementStatus,
                    resp.Status, resp.CancellingExpireAt, resp.FirstLoginToApp, resp.Type, resp.UnionId),
                    CamelJson);
            });

    public static Task Authorize(
        HttpContext context, LysKeyRing keyRing, IAccountStore accounts, DispatchOptions options) =>
        ExecuteLysAsync<IssueIdentityTokenRequest, PassportAuthorizeResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.FetchOrCreateTokenSessionAsync(
                    new TokenSessionRequest(req.HeiToken, req.ChannelToken, req.Udid, req.ChannelName, null, null),
                    options.AutoCreateAccount);
                return new PassportAuthorizeResponse(
                    account is not null,
                    account?.SdkUid ?? "",
                    account?.HeiToken ?? "",
                    account?.ChannelToken ?? "",
                    account?.ChannelToken ?? "");
            });

    public static Task RiskCheckAccount(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<RiskCheckRequest, RiskCheckResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            (_, _) => Task.FromResult(new RiskCheckResponse("PASS", false, 0)));

    public static Task RiskBindDevice(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<RiskCheckRequest, RiskBindDeviceResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            (_, _) => Task.FromResult(new RiskBindDeviceResponse(0, true)));

    public static Task MarketingQuery(HttpContext context, LysKeyRing keyRing, IAccountStore accounts) =>
        ExecuteLysAsync<MarketingSubRequest, MarketingSubResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.FindByTokenAsync(req.HeiToken, req.ChannelToken);
                return new MarketingSubResponse(account?.MarketingSubscribed ?? false, 0);
            });

    public static Task MarketingSet(HttpContext context, LysKeyRing keyRing, IAccountStore accounts, bool enabled) =>
        ExecuteLysAsync<MarketingSubRequest, MarketingSubResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.SetMarketingSubscriptionAsync(req.HeiToken, req.ChannelToken, enabled);
                return new MarketingSubResponse(account?.MarketingSubscribed ?? enabled, 0);
            });

    public static async Task GetSignedUrl(HttpContext context)
    {
        var data = await context.Request.ReadFormFieldAsync("data", context.RequestAborted);
        var urls = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(data) &&
            HeSdkCipher.TryDecryptFormData(data, gunzip: true, out var json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var host = doc.RootElement.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
                if (doc.RootElement.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in paths.EnumerateArray())
                    {
                        var path = p.GetString();
                        if (!string.IsNullOrWhiteSpace(path))
                            urls[path] = path.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                ? path
                                : host.TrimEnd('/') + "/" + path.TrimStart('/');
                    }
                }
            }
            catch (JsonException)
            {
            }
        }
        await SendJson(context.Response, new SignedUrlResponse(0, "", urls), context: CamelJson);
    }
}
