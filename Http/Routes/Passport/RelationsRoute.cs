using System.Text.Json;
using SilverPalace.Database;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;

namespace SilverPalace.Http.Routes.Passport;

public sealed class RelationsRoute : BaseRoute
{
    public static async Task Handle(HttpContext context, IAccountStore accounts)
    {
        var data = await context.Request.ReadFormFieldAsync("data", context.RequestAborted);
        if (string.IsNullOrWhiteSpace(data))
            data = await context.Request.ReadBodyTextAsync(context.RequestAborted);

        PassportRelationsPayload? payload = null;
        if (!string.IsNullOrWhiteSpace(data))
        {
            string? json = HeSdkCipher.TryDecryptFormData(data, gunzip: false, out var decrypted)
                ? decrypted
                : (data.TrimStart().StartsWith('{') ? data : null);

            if (json is not null)
            {
                try
                {
                    payload = SilverPalace.Serialization.AotJson.Deserialize<PassportRelationsPayload>(json, SilverPalace.Serialization.AotJson.Exact);
                }
                catch (JsonException)
                {
                }
            }
        }

        if (payload is not null)
        {
            await accounts.UpdateRelationsAsync(
                payload.SdkUid,
                payload.HeiToken,
                payload.ChannelUid,
                payload.Udid,
                payload.Nickname,
                payload.Platform,
                payload.LoginChannel);
        }

        await SendJson(context.Response, new PassportRelationsResponse());
    }
}
