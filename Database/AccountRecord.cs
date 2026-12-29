namespace SilverPalace.Database;

public sealed record AccountRecord(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string HeiToken,
    string ChannelToken,
    long TokenExpireAtMs,
    string? Phone,
    string? Email,
    string? PasswordHash,
    string? Udid,
    string ChannelName,
    string? SubChannelName,
    string Platform,
    string? Nickname,
    bool IsGuest,
    bool MarketingSubscribed,
    long BanEndTime,
    string? BanReason,
    long CreatedAtMs,
    long UpdatedAtMs)
{
    public bool IsBanned(long nowUnixSeconds) => BanEndTime == -1 || BanEndTime > nowUnixSeconds;

    public string GetUnionId() =>
        !string.IsNullOrWhiteSpace(Phone)
            ? (Phone.Contains('-', StringComparison.Ordinal) ? Phone : $"86-{Phone}")
            : (!string.IsNullOrWhiteSpace(Email) ? Email : SdkUid);

    public string GetMaskedPhone()
    {
        if (string.IsNullOrWhiteSpace(Phone)) return "";
        var digits = Phone.Trim();
        var dash = digits.IndexOf('-');
        if (dash >= 0 && dash + 1 < digits.Length) digits = digits[(dash + 1)..];
        if (digits.Length < 7) return digits;
        return $"{digits[..3]}****{digits[^4..]}";
    }

    public string GetMaskedEmail()
    {
        if (string.IsNullOrWhiteSpace(Email)) return "";
        var trimmed = Email.Trim();
        var at = trimmed.IndexOf('@');
        if (at <= 0) return trimmed;
        var local = trimmed[..at];
        var domain = trimmed[at..];
        var prefix = local.Length <= 2 ? local[..1] : local[..2];
        return $"{prefix}****{domain}";
    }
}

public sealed record TokenSessionRequest(
    string? HeiToken,
    string? ChannelToken,
    string? Udid,
    string? ChannelName,
    string? SubChannelName,
    string? Platform);

public sealed record PassportLoginRequest(
    string? Account,
    string? Phone,
    string? Email,
    string? Password,
    string? VerifyCode,
    string? Udid,
    string? ChannelName,
    string? SubChannelName,
    string? Platform,
    bool IsRegister = false);

public sealed record TcpLoginResolution(AccountRecord Account, string CanonicalOwnerKey);
