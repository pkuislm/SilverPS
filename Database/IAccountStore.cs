namespace SilverPalace.Database;

public interface IAccountStore
{
    Task<AccountRecord?> FindByTokenAsync(string? heiToken, string? channelToken);
    Task<AccountRecord?> FindByIdentifierAsync(string identifier);
    Task<AccountRecord?> FetchOrCreateTokenSessionAsync(TokenSessionRequest request, bool autoCreate);
    Task<(AccountRecord? Account, string? Error)> LoginOrRegisterAsync(PassportLoginRequest request, bool autoCreate);
    Task<bool> ResetPasswordAsync(string accountOrPhoneOrEmail, string newPassword);
    Task<AccountRecord> CreateAccountAsync(string? phone, string? email, string? password,
        string? udid = null, string channelName = "mobile");
    Task UpdateRelationsAsync(string? sdkUid, string? heiToken, string? channelUid, string? udid,
        string? nickname, string? platform, string? channelName);
    Task<AccountRecord?> SetMarketingSubscriptionAsync(string? heiToken, string? channelToken, bool enabled);
    Task<AccountRecord?> SetBanAsync(string identifier, long banEndTimeUnixSeconds, string? reason);
    Task<IReadOnlyList<AccountRecord>> ListAsync(int limit = 100);
}
