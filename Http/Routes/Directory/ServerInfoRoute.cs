using SilverPalace.Database;
using SilverPalace.Http.Models;

namespace SilverPalace.Http.Routes.Directory;

public sealed class ServerInfoRoute : BaseRoute
{
    public static async Task Handle(
        HttpContext context,
        IAccountStore accounts,
        DispatchOptions options,
        TimeProvider clock,
        string? branch = null,
        string? env = null)
    {
        var q = context.Request.Query;
        var heiToken = q["hei_token"].FirstOrDefault();
        var channelToken = q["channel_token"].FirstOrDefault();
        var sBranch = q["sBranch"].FirstOrDefault() ?? branch ?? options.Branch;
        var sTag = q["sTag"].FirstOrDefault() ?? env ?? options.Tag;
        var skipAuth = q["skip_auth"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(heiToken) && options.RequireTokenForServerInfo && skipAuth != "1")
        {
            await SendJson(context.Response, new ServerInfoResponse
            {
                Code = 1038,
                ErrorMsg = "Auth failed, hei_token empty",
                ServerInfo = [],
                AuthInfo = new ServerAuthInfo()
            });
            return;
        }

        AccountRecord? account = null;
        if (!string.IsNullOrWhiteSpace(heiToken) || !string.IsNullOrWhiteSpace(channelToken))
            account = await accounts.FindByTokenAsync(heiToken, channelToken);

        if (account is not null && account.IsBanned(clock.GetUtcNow().ToUnixTimeSeconds()))
        {
            await SendJson(context.Response, new ServerInfoResponse
            {
                Code = 1039,
                ErrorMsg = account.BanReason ?? "Account banned",
                ServerInfo = [],
                AuthInfo = new ServerAuthInfo()
            });
            return;
        }

        var host = !string.IsNullOrWhiteSpace(options.PublicHost)
            ? options.PublicHost.Trim()
            : (string.IsNullOrWhiteSpace(context.Request.Host.Host) ? "127.0.0.1" : context.Request.Host.Host);
        var endpoint = new ServerEndpointAddr { Ip = host, Port = options.SilverPort };

        var response = new ServerInfoResponse
        {
            Code = 200,
            ErrorMsg = "",
            ServerInfo =
            [
                new ServerInfoEntry
                {
                    Id = options.ServerId,
                    WorldId = options.WorldId,
                    Name = options.ServerName,
                    Addr = endpoint,
                    Addrs = [endpoint],
                    Branch = sBranch,
                    Private = 0,
                    Tag = sTag,
                    Status = 1
                }
            ],
            AuthInfo = new ServerAuthInfo
            {
                Phone = account?.GetMaskedPhone() ?? "",
                Mail = account?.GetMaskedEmail() ?? ""
            }
        };

        await SendJson(context.Response, response);
    }
}
