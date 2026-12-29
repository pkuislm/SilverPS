using System.Text.Json.Serialization;

namespace SilverPalace.Http.Models;

public sealed class FetchCurrentTokenRequest
{
    public string? Platform { get; set; }
    public string? ChannelName { get; set; }
    public string? SubChannelName { get; set; }
    public string? AppId { get; set; }
    public string? Udid { get; set; }
    public string? ServerNode { get; set; }
    public string? HeiToken { get; set; }
    public string? ChannelToken { get; set; }
    public string? AvatarPermission { get; set; }
}

public sealed class FetchCurrentTokenResponse
{
    [JsonPropertyName("loginStatus")] public string LoginStatus { get; set; } = "LOGIN_SUCCESS";
    [JsonPropertyName("channelUid")] public string ChannelUid { get; set; } = "";
    [JsonPropertyName("channelToken")] public string ChannelToken { get; set; } = "";
    [JsonPropertyName("idToken")] public string? IdToken { get; set; }
    [JsonPropertyName("heiToken")] public string HeiToken { get; set; } = "";
    [JsonPropertyName("expireTime")] public long ExpireTime { get; set; }
    [JsonPropertyName("sdkUid")] public string SdkUid { get; set; } = "";
    [JsonPropertyName("serverId")] public string ServerId { get; set; } = "975";
    [JsonPropertyName("subChannelName")] public string? SubChannelName { get; set; }
    [JsonPropertyName("platform")] public string Platform { get; set; } = "windows_release";
    [JsonPropertyName("passportId")] public long PassportId { get; set; }
    [JsonPropertyName("identityType")] public int? IdentityType { get; set; }
    [JsonPropertyName("privacyAgreementStatus")] public int? PrivacyAgreementStatus { get; set; }
    [JsonPropertyName("status")] public int Status { get; set; } = 1;
    [JsonPropertyName("cancellingExpireAt")] public long? CancellingExpireAt { get; set; }
    [JsonPropertyName("firstLoginToApp")] public bool FirstLoginToApp { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "cache";
    [JsonPropertyName("unionid")] public string UnionId { get; set; } = "";
}

public sealed class RoleQueryRequest
{
    public string? RoleQueryScope { get; set; }
    public string? ChannelToken { get; set; }
    public string? HeiToken { get; set; }
}

public sealed class RoleQueryResponse
{
    [JsonPropertyName("list")] public List<PassportRoleItem> List { get; set; } = [];
}

public sealed class LocalizedAppName
{
    [JsonPropertyName("lang")] public string Lang { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
}

public sealed class PassportRoleItem
{
    public static readonly IReadOnlyList<LocalizedAppName> SilverPalaceAppNames =
    [
        new() { Lang = "de", Value = "Silver Palace" },
        new() { Lang = "en-us", Value = "Silver Palace" },
        new() { Lang = "zh-cn", Value = "白银之城" },
        new() { Lang = "zh-tw", Value = "白銀之城" },
        new() { Lang = "ko-kr", Value = "실버 팰리스" },
        new() { Lang = "ja-jp", Value = "白銀の城" },
        new() { Lang = "ru", Value = "Silver Palace" },
        new() { Lang = "ko", Value = "실버 팰리스" },
        new() { Lang = "pt", Value = "Silver Palace" },
        new() { Lang = "en", Value = "Silver Palace" },
        new() { Lang = "zh_hant", Value = "白銀之城" },
        new() { Lang = "it", Value = "Silver Palace" },
        new() { Lang = "fr", Value = "Silver Palace" },
        new() { Lang = "pt_br", Value = "Silver Palace" },
        new() { Lang = "esla", Value = "Silver Palace" },
        new() { Lang = "es", Value = "Silver Palace" },
        new() { Lang = "ar", Value = "Silver Palace" },
        new() { Lang = "zh_hans", Value = "白银之城" },
        new() { Lang = "th", Value = "Silver Palace" },
        new() { Lang = "ja", Value = "白銀の城" },
        new() { Lang = "pi", Value = "Silver Palace" },
        new() { Lang = "id", Value = "Silver Palace" },
        new() { Lang = "pl", Value = "Silver Palace" },
        new() { Lang = "tr", Value = "Silver Palace" }
    ];

    [JsonPropertyName("appId")] public string AppId { get; set; } = "silver";
    [JsonPropertyName("appName")] public IReadOnlyList<LocalizedAppName> AppName { get; set; } = SilverPalaceAppNames;
    [JsonPropertyName("sdkUid")] public string SdkUid { get; set; } = "";
    [JsonPropertyName("serverId")] public string ServerId { get; set; } = "975";
    [JsonPropertyName("serverName")] public string ServerName { get; set; } = "官方服";
    [JsonPropertyName("roleUid")] public string RoleUid { get; set; } = "";
    [JsonPropertyName("roleName")] public string RoleName { get; set; } = "";
    [JsonPropertyName("headImg")] public string HeadImg { get; set; } = "";
    [JsonPropertyName("serverType")] public string ServerType { get; set; } = "FORMAL";
    [JsonPropertyName("bindingType")] public string BindingType { get; set; } = "AUTO";
    [JsonPropertyName("bindAt")] public long BindAt { get; set; }
    [JsonPropertyName("channelName")] public string ChannelName { get; set; } = "mobile";
    [JsonPropertyName("roleStatus")] public int RoleStatus { get; set; }
    [JsonPropertyName("updatedAt")] public long UpdatedAt { get; set; }
    [JsonPropertyName("extParams")] public string ExtParams { get; set; } = "{}";
    [JsonPropertyName("avatarKey")] public string AvatarKey { get; set; } = "22210012";
}

public sealed class IssueIdentityTokenRequest
{
    public string? ChannelToken { get; set; }
    public string? HeiToken { get; set; }
    public string? Udid { get; set; }
    public string? ChannelName { get; set; }
}

public sealed class IssueIdentityTokenResponse
{
    [JsonPropertyName("identityToken")] public string IdentityToken { get; set; } = "";
    [JsonPropertyName("expireDuration")] public int ExpireDuration { get; set; } = 86400;
}

public sealed class PassportRelationsPayload
{
    public string? SdkUid { get; set; }
    public string? AppId { get; set; }
    public string? Platform { get; set; }
    public string? ServerNode { get; set; }
    public string? GameUserId { get; set; }
    public string? LoginChannel { get; set; }
    public string? Os { get; set; }
    public string? Nickname { get; set; }
    public string? HeadImg { get; set; }
    public int Type { get; set; }
    public string? ChannelUid { get; set; }
    public string? Udid { get; set; }
    public string? HeiToken { get; set; }
}

public sealed class PassportRelationsResponse
{
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("message")] public string Message { get; set; } = "";
    [JsonPropertyName("ret")] public string Ret { get; set; } = "success";
}

public sealed class SafeLoginRequest
{
    public string? Account { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string? Passwd { get; set; }
    public string? Code { get; set; }
    public string? VerifyCode { get; set; }
    public string? SafeCode { get; set; }
    public string? Udid { get; set; }
    public string? ChannelName { get; set; }
    public string? SubChannelName { get; set; }
    public string? ChannelUid { get; set; }
    public string? ChannelToken { get; set; }
    public string? DeviceModel { get; set; }
    public string? DeviceBrand { get; set; }
    public string? ExtraParams { get; set; }
    public string? Platform { get; set; }
    public string? AppId { get; set; }
    public string? ServerNode { get; set; }
}

public sealed class SafeCodeRequest
{
    public string? Platform { get; set; }
    public string? ChannelName { get; set; }
    public string? AppId { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Account { get; set; }
    public string? ClientIp { get; set; }
    public string? Source { get; set; }
    public string? Udid { get; set; }
}

public sealed class SafeCodeResponse
{
    [JsonPropertyName("coolDownSeconds")] public int CoolDownSeconds { get; set; } = 60;
    [JsonPropertyName("codeLength")] public int CodeLength { get; set; } = 0;
}

public sealed class QrRefreshTokenRequest
{
    public string? Platform { get; set; }
    public string? ChannelName { get; set; }
    public string? SubChannelName { get; set; }
    public string? AppId { get; set; }
    public string? Udid { get; set; }
    public string? Ip { get; set; }
    public string? RefreshToken { get; set; }
}

public sealed class RiskCheckRequest
{
    public string? AppId { get; set; }
    public string? ServerNode { get; set; }
    public string? Account { get; set; }
    public string? Udid { get; set; }
    public string? ChannelName { get; set; }
    public string? SdkUid { get; set; }
    public long? PassportId { get; set; }
    public string? Platform { get; set; }
}

public sealed class MarketingSubRequest
{
    public string? ChannelToken { get; set; }
    public string? HeiToken { get; set; }
    public string? AuthorizationSource { get; set; }
}
