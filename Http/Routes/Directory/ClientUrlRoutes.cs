using SilverPalace.Database;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;

namespace SilverPalace.Http.Routes.Directory;

public sealed class ClientUrlRoutes : BaseRoute
{
    public static Task QueryClientUrl(HttpContext context, DispatchOptions options)
    {
        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}";
        var region = context.Request.Query["region"].FirstOrDefault() ?? "cn_release";
        var area = "CN";

        // CPPUtil.InsertServicePrefix automatically inserts /<branch>/<env> right after scheme://host:port
        // for AnnouncementUrl, HotUpdateUrl, and ServerUrl.
        RegionUrlEntry BuildRegion(uint worldId, string name) => new()
        {
            Urls = new RegionServiceUrls
            {
                AnnouncementUrl = baseUrl,
                GachaRecordUrl = $"{baseUrl}/gacha/redirect",
                HotUpdateUrl = baseUrl,
                ServerUrl = $"{baseUrl}/server_info"
            },
            Worlds = [new RegionWorldEntry { World = worldId, Name = name }]
        };

        var response = new QueryClientUrlResponse
        {
            ReqResult = "OK",
            ErrorCode = "",
            Ext = "",
            Data = new ClientUrlData
            {
                Configured = true,
                Audit = false,
                Ea = false,
                Area = area,
                Region = region,
                Urls = new Dictionary<string, RegionUrlEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    ["CN"] = BuildRegion(options.WorldId, options.ServerName),
                    ["ASIA"] = BuildRegion(options.WorldId, options.ServerName),
                    ["EU"] = BuildRegion(options.WorldId, options.ServerName),
                    ["HMT"] = BuildRegion(options.WorldId, options.ServerName),
                    ["NA"] = BuildRegion(options.WorldId, options.ServerName)
                }
            }
        };
        return SendJson(context.Response, response);
    }

    public static Task QueryQualityDevice(HttpContext context) =>
        SendText(context.Response, "{}", contentType: "application/json; charset=utf-8");

    public static async Task QueryVersionRes(
        HttpContext context,
        HotUpdateManifestService hotUpdateService,
        IAccountStore? accounts = null,
        string? branch = null,
        string? env = null)
    {
        var heiToken = context.Request.Query["hei_token"].FirstOrDefault();
        var channelToken = context.Request.Query["channel_token"].FirstOrDefault();
        AccountRecord? account = null;
        if (!string.IsNullOrWhiteSpace(heiToken) && accounts is not null)
            account = await accounts.FindByTokenAsync(heiToken, channelToken);

        var userId = account?.SdkUid ?? "";
        var isLocalAccountToken = account is not null;
        var data = await hotUpdateService.QueryManifestDataAsync(
            context, branch, env, isLocalAccountToken, context.RequestAborted);

        var response = new QueryVersionResEnvelope
        {
            ReqResult = "OK",
            ErrorCode = "",
            Ext = $"userid:{userId}",
            Data = data
        };
        await SendJson(context.Response, response);
    }

    public static Task Notices(HttpContext context, TimeProvider clock)
    {
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var lang = context.Request.Query["language"].FirstOrDefault() ?? "zh_CN";
        var response = new NoticeListResponse
        {
            Code = 20000,
            Ret = new NoticeListRet
            {
                Data =
                [
                    new NoticeItem
                    {
                        NoticeId = 1,
                        ContentList =
                        [
                            new NoticeContentItem
                            {
                                LanguageType = lang,
                                ShortTitle = "SilverPalacePS",
                                NoticeContent = "<Title1>SilverPalacePS Local Server</>\n<Text>Connected to local dispatch server.</>"
                            }
                        ],
                        NoticeType = 1,
                        NoticeTimerType = 1,
                        PushTime = nowMs,
                        EndTimeType = 1,
                        EndTime = 0,
                        CreateTime = nowMs,
                        UpdateTime = nowMs,
                        Priority = 10
                    }
                ]
            }
        };
        return SendJson(context.Response, response);
    }

    public static Task GachaRedirect(HttpContext context) =>
        SendJson(context.Response, new GachaRedirectResponse(0, "ok", new GachaRedirectData([])), context: CamelJson);
}
