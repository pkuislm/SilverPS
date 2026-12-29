using System.Text.Json;
using System.Text.Json.Serialization;
using SilverPalace.Game.Player;
using SilverPalace.Resource;

namespace SilverPalace.Http.Models;

public sealed record ApiErrorResponse(
    string Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CaptureId = null);

public sealed class LysDataEnvelope
{
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("data")] public JsonElement? Data { get; set; }
}

public sealed class LysRetEnvelope
{
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("ret")] public JsonElement? Ret { get; set; }
}

// Development API DTOs
public sealed record CreateAccountRequest(string? Phone, string? Email, string? Password, string? Udid, string? ChannelName);
public sealed record BanAccountRequest(long BanEndTime, string? Reason);
public sealed record HotUpdateAuthRequest(string? HeiToken, string? ChannelToken, string? ChannelName, string? AppId, string? AuthVer);

public sealed record DevHealthResponse(
    string Version,
    string Coverage,
    string ContentHash,
    int TableCount,
    int? ItemCount,
    int MessageCount,
    int CommandCount,
    int Online,
    string ResourceStore,
    string PlayerStore,
    string? LysServerPublicKey);

public sealed record DevTablesResponse(
    IReadOnlyList<string> PreloadNames,
    IReadOnlyList<string> LoadedNames);

public sealed record DevTableDetailResponse(
    string Name,
    string Path,
    int RowCount,
    IReadOnlyList<TableColumn> Columns);

public sealed record DevItemResponse(uint Id, int Rarity, uint HoldLimit);

public sealed record DevLysInfoResponse(string ServerPublicKeyBase64, string[] Services);

public sealed record DevAccountItem(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string Phone,
    string Email,
    string? Udid,
    string ChannelName,
    string Platform,
    string? Nickname,
    bool IsGuest,
    long BanEndTime,
    string? BanReason,
    long UpdatedAtMs);

public sealed record DevAccountDetailResponse(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string Phone,
    string Email,
    string? Udid,
    string ChannelName,
    string Platform,
    string? Nickname,
    bool IsGuest,
    long BanEndTime,
    string? BanReason,
    long UpdatedAtMs,
    PassportRoleSummary? Role);

public sealed record DevAccountCreatedResponse(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string HeiToken,
    string ChannelToken,
    long TokenExpireAtMs,
    string Phone,
    string Email);

public sealed record DevAccountBanResponse(string SdkUid, long BanEndTime, string? BanReason);

// Passport / Identity DTOs
public sealed record ResetPasswordResponse(int Status, string Message);
public sealed record QrRefreshTokenResponse(string RefreshToken);
public sealed record LoginStatePendingResponse(int State);
public sealed record LoginStateSuccessResponse(
    int State,
    string LoginStatus,
    string ChannelUid,
    string ChannelToken,
    string? IdToken,
    string HeiToken,
    long ExpireTime,
    string SdkUid,
    string ServerId,
    string? SubChannelName,
    string Platform,
    long PassportId,
    int? IdentityType,
    int? PrivacyAgreementStatus,
    int Status,
    long? CancellingExpireAt,
    bool FirstLoginToApp,
    string Type,
    string Unionid);
public sealed record PassportAuthorizeResponse(bool Authorized, string SdkUid, string HeiToken, string ChannelToken, string Code);
public sealed record RiskCheckResponse(string RiskLevel, bool NeedVerify, int Status);
public sealed record RiskBindDeviceResponse(int Status, bool Bound);
public sealed record MarketingSubResponse(bool Enabled, int Status);
public sealed record SignedUrlResponse(int Code, string Message, Dictionary<string, string> Ret);
public sealed record RoleExtParamsDto(uint Level, string AvatarKey, bool StoreStatus);
public sealed record IdentityJwtPayload(
    string Sub,
    string ExtraData,
    string SdkUid,
    string AppId,
    string ChannelName,
    long Exp,
    long Iat,
    long PassportId);

// Payment DTOs
public sealed record PaymentPayResponse(string OrderId, string Status, bool Paid);
public sealed record PaymentCheckedOrderItem(string OrderId, string GameOrderId, string GoodsId, string Currency, string Price, string Status);
public sealed record PaymentOrderCheckResponse(PaymentCheckedOrderItem[] Orders);
public sealed record PaymentOrderTokenResponse(string OrderId, string OrderToken);
public sealed record PaymentActionPostResponse(string OrderId, string Status);
public sealed record PaymentActionGetData(string Action, string Status);

// Directory DTOs
public sealed class QueryVersionResEnvelope
{
    [JsonPropertyName("ReqResult")] public string ReqResult { get; set; } = "OK";
    [JsonPropertyName("ErrorCode")] public string ErrorCode { get; set; } = "";
    [JsonPropertyName("Ext")] public string Ext { get; set; } = "userid:";
    [JsonPropertyName("Data")] public JsonElement Data { get; set; }
}
public sealed record GachaRedirectData(JsonElement[] Records);
public sealed record GachaRedirectResponse(int Code, string Message, GachaRedirectData Data);

// Support / Cube DTOs
public sealed record DynamicDcConfigResponse(int Code, string? Message, JsonElement? Ret);
public sealed record GeoIpResponse(int Code, string CountryCode, string Region, string Ip);
public sealed class LaunchStubRequest { }
public sealed record LaunchStubResponse(string Status, JsonElement[] Items);
public sealed record CubeRealNameData(CubeRealNameInfo Info);
public sealed record CubeSuccessData(bool Success);
public sealed record CubeRelationInfo(
    string Operation,
    string LoginChannel,
    string ThirdPartyUnionId,
    string ThirdPartyAppUserId,
    string GameUserId,
    string UnionId);
public sealed record CubeRelationData(CubeRelationInfo Info);
public sealed record CubeHeartbeatData(bool Success, int RemainGameTime, int ForbiddenGameReason, CubePopupInfo PopupInfo);
public sealed record CubePaymentData(
    bool Success,
    int RemainPaymentAmount,
    int PaymentSingleLimit,
    int PaymentDailyLimit,
    int PaymentMonthlyLimit,
    int ForbiddenPaymentReason,
    CubePopupInfo PopupInfo);
public sealed record CubeGeoIpData(string CountryCode, string Region, bool IsDomestic);
public sealed record CubeResponseEnvelope(int Code, JsonElement Data);
public sealed record LogServiceResponse(int BodyBytes, string Message, int Code);
public sealed record CrashReportResponse(int Code, int Parsed, int BackedUp, int Skipped, JsonElement[] Files);
