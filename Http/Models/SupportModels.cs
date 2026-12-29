using System.Text.Json.Serialization;

namespace SilverPalace.Http.Models;

public sealed class LocalizationVersionRequest
{
    public string? AppId { get; set; }
    public string? Platform { get; set; }
    public string? ClientType { get; set; }
    public string? ClientIp { get; set; }
}

public sealed class LocalizationVersionResponse
{
    [JsonPropertyName("clientType")] public string ClientType { get; set; } = "pc";
    [JsonPropertyName("cdnUrl")] public string CdnUrl { get; set; } = "";
    [JsonPropertyName("appId")] public string AppId { get; set; } = "silver";
    [JsonPropertyName("fileKey")] public string FileKey { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "v20261210009";
    [JsonPropertyName("fallback")] public bool Fallback { get; set; } = true;
    [JsonPropertyName("platform")] public string Platform { get; set; } = "windows_release";
    [JsonPropertyName("md5")] public string Md5 { get; set; } = "";
}

public sealed class CubePopupInfo
{
    [JsonPropertyName("popup")] public bool Popup { get; set; }
    [JsonPropertyName("mode")] public string Mode { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("content")] public string Content { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("btnClickAction")] public string BtnClickAction { get; set; } = "";
}

public sealed class CubeRealNameInfo
{
    [JsonPropertyName("gameUserId")] public string GameUserId { get; set; } = "";
    [JsonPropertyName("status")] public int Status { get; set; } = 1;
    [JsonPropertyName("isAdult")] public string IsAdult { get; set; } = "adult";
    [JsonPropertyName("age")] public int Age { get; set; } = 24;
    [JsonPropertyName("ageRange")] public List<int> AgeRange { get; set; } = [];
    [JsonPropertyName("joinedGuidance")] public bool JoinedGuidance { get; set; }
    [JsonPropertyName("ruleSource")] public string RuleSource { get; set; } = "nation";
    [JsonPropertyName("payRuleSource")] public string PayRuleSource { get; set; } = "nation";
    [JsonPropertyName("remainPaymentAmount")] public int RemainPaymentAmount { get; set; } = -1;
    [JsonPropertyName("paymentSingleLimit")] public int PaymentSingleLimit { get; set; } = -1;
    [JsonPropertyName("paymentDailyLimit")] public int PaymentDailyLimit { get; set; } = -1;
    [JsonPropertyName("paymentMonthlyLimit")] public int PaymentMonthlyLimit { get; set; } = -1;
    [JsonPropertyName("paymentRestoreTime")] public long PaymentRestoreTime { get; set; }
    [JsonPropertyName("restoreRemainPaymentAmount")] public int RestoreRemainPaymentAmount { get; set; }
    [JsonPropertyName("forbiddenPaymentReason")] public int ForbiddenPaymentReason { get; set; }
    [JsonPropertyName("timeRuleSource")] public string TimeRuleSource { get; set; } = "nation";
    [JsonPropertyName("serverTimestamp")] public long ServerTimestamp { get; set; }
    [JsonPropertyName("remainGameTime")] public int RemainGameTime { get; set; } = -1;
    [JsonPropertyName("gameTimeRestoreTime")] public long GameTimeRestoreTime { get; set; }
    [JsonPropertyName("restoreRemainGameTime")] public int RestoreRemainGameTime { get; set; }
    [JsonPropertyName("forbiddenGameReason")] public int ForbiddenGameReason { get; set; }
    [JsonPropertyName("popupInfo")] public CubePopupInfo PopupInfo { get; set; } = new();
    [JsonPropertyName("playablePopupInfo")] public CubePopupInfo PlayablePopupInfo { get; set; } = new();
    [JsonPropertyName("agreeToShare")] public bool AgreeToShare { get; set; } = true;
}
