using SilverPalace.Database;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;

namespace SilverPalace.Http.Routes.Passport;

public sealed class FetchCurrentTokenRoute : LysRouteBase
{
    public static Task Handle(
        HttpContext context,
        LysKeyRing keyRing,
        IAccountStore accounts,
        DispatchOptions options,
        TimeProvider clock,
        HotUpdateManifestService? hotUpdateService = null) =>
        ExecuteLysAsync<FetchCurrentTokenRequest, FetchCurrentTokenResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                if (!string.IsNullOrWhiteSpace(req.HeiToken) &&
                    !string.IsNullOrWhiteSpace(req.ChannelToken) &&
                    await accounts.FindByTokenAsync(req.HeiToken, req.ChannelToken) is null)
                {
                    hotUpdateService?.TryHarvestCandidateTokens(
                        req.HeiToken, req.ChannelToken, req.ChannelName, req.AppId);
                }

                var record = await accounts.FetchOrCreateTokenSessionAsync(
                    new TokenSessionRequest(
                        req.HeiToken,
                        req.ChannelToken,
                        req.Udid,
                        req.ChannelName,
                        req.SubChannelName,
                        req.Platform),
                    options.AutoCreateAccount);

                if (record is null)
                {
                    return new FetchCurrentTokenResponse
                    {
                        LoginStatus = "LOGIN_FAILED",
                        ServerId = options.WorldId.ToString(),
                        Platform = req.Platform ?? "windows_release",
                        Status = 0,
                        Type = "cache"
                    };
                }

                return BuildResponse(record, options, clock, type: "cache", req.Platform);
            });

    internal static FetchCurrentTokenResponse BuildResponse(
        AccountRecord record,
        DispatchOptions options,
        TimeProvider clock,
        string type,
        string? requestedPlatform = null,
        string? subChannelName = null)
    {
        if (record.IsBanned(clock.GetUtcNow().ToUnixTimeSeconds()))
        {
            return new FetchCurrentTokenResponse
            {
                LoginStatus = "ACCOUNT_BANNED",
                SdkUid = record.SdkUid,
                ServerId = options.WorldId.ToString(),
                Platform = requestedPlatform ?? record.Platform,
                PassportId = record.PassportId,
                Status = 2,
                Type = type
            };
        }

        return new FetchCurrentTokenResponse
        {
            LoginStatus = "LOGIN_SUCCESS",
            ChannelUid = record.ChannelUid,
            ChannelToken = record.ChannelToken,
            IdToken = null,
            HeiToken = record.HeiToken,
            ExpireTime = record.TokenExpireAtMs,
            SdkUid = record.SdkUid,
            ServerId = options.WorldId.ToString(),
            SubChannelName = subChannelName,
            Platform = requestedPlatform ?? record.Platform,
            PassportId = record.PassportId,
            IdentityType = 1,
            PrivacyAgreementStatus = 1,
            Status = 1,
            CancellingExpireAt = null,
            FirstLoginToApp = false,
            Type = type,
            UnionId = record.GetUnionId()
        };
    }
}
