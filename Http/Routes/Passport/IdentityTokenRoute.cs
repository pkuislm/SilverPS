using SilverPalace.Database;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;

namespace SilverPalace.Http.Routes.Passport;

public sealed class IdentityTokenRoute : LysRouteBase
{
    public static Task Handle(
        HttpContext context,
        LysKeyRing keyRing,
        IAccountStore accounts,
        IdentityTokenIssuer issuer,
        DispatchOptions options) =>
        ExecuteLysAsync<IssueIdentityTokenRequest, IssueIdentityTokenResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.FetchOrCreateTokenSessionAsync(
                    new TokenSessionRequest(
                        req.HeiToken,
                        req.ChannelToken,
                        req.Udid,
                        req.ChannelName,
                        null,
                        null),
                    options.AutoCreateAccount);

                if (account is null)
                    return new IssueIdentityTokenResponse();

                var (token, duration) = issuer.Issue(account, req.ChannelName);
                return new IssueIdentityTokenResponse
                {
                    IdentityToken = token,
                    ExpireDuration = duration
                };
            });
}
