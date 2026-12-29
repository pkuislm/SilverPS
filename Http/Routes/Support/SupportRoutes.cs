using System.Text.Json;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Serialization;

namespace SilverPalace.Http.Routes.Support;

public sealed class SupportRoutes : LysRouteBase
{
    public static Task LocalizationCurrentVersion(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<LocalizationVersionRequest, LocalizationVersionResponse>(
            context,
            keyRing,
            LysCryptoConstants.ClientSupportService,
            (req, _) => Task.FromResult(new LocalizationVersionResponse
            {
                ClientType = req.ClientType ?? "pc",
                CdnUrl = "",
                AppId = req.AppId ?? "silver",
                FileKey = "",
                Version = "v20261210009",
                Fallback = true,
                Platform = req.Platform ?? "windows_release",
                Md5 = ""
            }),
            nullMessage: true);

    public static Task DynamicDcConfig(HttpContext context) =>
        SendJson(context.Response, new DynamicDcConfigResponse(0, null, null), context: CamelJson);

    public static Task GeoIp(HttpContext context) =>
        SendJson(context.Response, new GeoIpResponse(0, "CN", "CN", "127.0.0.1"), context: CamelJson);

    public static Task LaunchStub(HttpContext context, LysKeyRing keyRing) =>
        ExecuteLysAsync<LaunchStubRequest, LaunchStubResponse>(
            context,
            keyRing,
            LysCryptoConstants.LaunchService,
            (_, _) => Task.FromResult(new LaunchStubResponse("ok", [])));

    public static async Task CubeGateway(HttpContext context, DispatchOptions options, TimeProvider clock, string resource)
    {
        var timestamp = context.Request.Query["timestamp"].FirstOrDefault() ?? "";
        var encryption = context.Request.Query["encryption"].FirstOrDefault() ?? "";
        var gameUserId = context.Request.Query["gameUserId"].FirstOrDefault() ?? "";

        JsonDocument? reqDoc = null;
        if (!HttpMethods.IsGet(context.Request.Method))
        {
            var rawBody = await context.Request.ReadBodyTextAsync(context.RequestAborted);
            if (!string.IsNullOrWhiteSpace(rawBody))
            {
                string? jsonBody = null;
                if (string.Equals(encryption, "aes-128-cbc", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(options.CubeKey) &&
                    !string.IsNullOrWhiteSpace(timestamp))
                {
                    if (HeSdkCipher.TryDecryptCubePayload(options.CubeKey, timestamp, rawBody, out var decrypted))
                        jsonBody = decrypted;
                }
                else
                {
                    jsonBody = rawBody;
                }

                if (!string.IsNullOrWhiteSpace(jsonBody))
                {
                    try { reqDoc = JsonDocument.Parse(jsonBody); }
                    catch (JsonException) { reqDoc = null; }
                }
            }
        }

        using (reqDoc)
        {
            var reqRoot = reqDoc?.RootElement;
            string ReadField(string name, string fallback = "") =>
                reqRoot.HasValue && reqRoot.Value.ValueKind == JsonValueKind.Object &&
                reqRoot.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
                    ? prop.GetString() ?? fallback
                    : fallback;

            if (string.IsNullOrEmpty(gameUserId))
                gameUserId = ReadField("gameUserId");

            JsonElement payload = resource switch
            {
                "realnames" => AotJson.SerializeToElement(new CubeRealNameData(new CubeRealNameInfo
                {
                    GameUserId = gameUserId,
                    Status = 1,
                    IsAdult = "adult",
                    Age = 24,
                    ServerTimestamp = clock.GetUtcNow().ToUnixTimeSeconds(),
                    RemainPaymentAmount = -1,
                    PaymentSingleLimit = -1,
                    PaymentDailyLimit = -1,
                    PaymentMonthlyLimit = -1,
                    RemainGameTime = -1,
                    AgreeToShare = true
                }), CamelJson),
                "statuses" or "share_realnames" => AotJson.SerializeToElement(new CubeSuccessData(true), CamelJson),
                "relations" => AotJson.SerializeToElement(new CubeRelationData(new CubeRelationInfo(
                    ReadField("operation", "bind"),
                    ReadField("loginChannel", "mobile"),
                    ReadField("thirdPartyUnionId"),
                    ReadField("thirdPartyAppUserId", gameUserId),
                    gameUserId,
                    "")), CamelJson),
                "heartbeats" => AotJson.SerializeToElement(new CubeHeartbeatData(true, -1, 0, new CubePopupInfo()), CamelJson),
                "payments" => AotJson.SerializeToElement(new CubePaymentData(true, -1, -1, -1, -1, 0, new CubePopupInfo()), CamelJson),
                "geoips" => AotJson.SerializeToElement(new CubeGeoIpData("CN", "CN", true), CamelJson),
                _ => AotJson.SerializeToElement(new CubeSuccessData(true), CamelJson)
            };

            var responseEnvelope = new CubeResponseEnvelope(0, payload);
            if (string.Equals(encryption, "aes-128-cbc", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(options.CubeKey) &&
                !string.IsNullOrWhiteSpace(timestamp))
            {
                var json = AotJson.Serialize(responseEnvelope, CamelJson);
                var cipher = HeSdkCipher.EncryptCubePayload(options.CubeKey, timestamp, json);
                await SendText(context.Response, cipher, contentType: "application/json; charset=utf-8");
                return;
            }

            await SendJson(context.Response, responseEnvelope, context: CamelJson);
        }
    }

    public static Task Collect(HttpContext context) => SendNoContent(context.Response);

    public static Task LogService(HttpContext context) =>
        SendJson(context.Response, new LogServiceResponse((int)(context.Request.ContentLength ?? 0), "ok", 0), context: CamelJson);

    public static Task CrashReport(HttpContext context) =>
        SendJson(context.Response, new CrashReportResponse(0, 0, 1, 0, []), context: CamelJson);
}
