using System.Text.Json;
using SilverPalace.Database;
using SilverPalace.Game.Player;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;

namespace SilverPalace.Http.Routes.Passport;

public sealed class RoleQueryRoute : LysRouteBase
{
    public static Task Handle(
        HttpContext context,
        LysKeyRing keyRing,
        IAccountStore accounts,
        IRoleStore roles,
        DispatchOptions options) =>
        ExecuteLysAsync<RoleQueryRequest, RoleQueryResponse>(
            context,
            keyRing,
            LysCryptoConstants.AccountService,
            async (req, _) =>
            {
                var account = await accounts.FindByTokenAsync(req.HeiToken, req.ChannelToken);
                if (account is null)
                    return new RoleQueryResponse();

                var summary = await roles.FindRoleSummaryAsync([account.SdkUid, account.ChannelUid, account.Udid ?? ""]);
                if (summary is null)
                    return new RoleQueryResponse();

                var avatarKey = summary.Gender == (int)Pb.Network.EnmGender.Male ? "22210012" : "22210011";
                var extParams = SilverPalace.Serialization.AotJson.Serialize(
                    new RoleExtParamsDto(summary.Level, avatarKey, false),
                    SilverPalace.Serialization.AotJson.Camel);

                return new RoleQueryResponse
                {
                    List =
                    [
                        new PassportRoleItem
                        {
                            AppId = "silver",
                            AppName = PassportRoleItem.SilverPalaceAppNames,
                            SdkUid = account.SdkUid,
                            ServerId = options.WorldId.ToString(),
                            ServerName = options.DisplayServerName,
                            RoleUid = summary.RoleId.ToString(),
                            RoleName = string.IsNullOrWhiteSpace(summary.Name) ? "侦探" : summary.Name,
                            HeadImg = "",
                            ServerType = "FORMAL",
                            BindingType = "AUTO",
                            BindAt = 0,
                            ChannelName = account.ChannelName,
                            RoleStatus = 0,
                            UpdatedAt = summary.UpdatedAtMs,
                            ExtParams = extParams,
                            AvatarKey = avatarKey
                        }
                    ]
                };
            });
}
