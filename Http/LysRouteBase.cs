using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Serialization;

namespace SilverPalace.Http;

public sealed class LysApiException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

public abstract class LysRouteBase : BaseRoute
{
    protected static async Task ExecuteLysAsync<TRequest, TResponse>(
        HttpContext context,
        LysKeyRing keyRing,
        string defaultService,
        Func<TRequest, HttpContext, Task<TResponse>> handler,
        bool nullMessage = false,
        string envelopeField = "data")
        where TRequest : new()
    {
        var traceId = Guid.NewGuid().ToString("N");
        context.Response.Headers["X-Trace-Id"] = traceId;

        var clientPub = context.Request.Headers[LysCryptoConstants.HeaderClientPub].FirstOrDefault();
        var rawBody = await context.Request.ReadBodyTextAsync(context.RequestAborted);

        if (!string.IsNullOrWhiteSpace(clientPub))
        {
            var service = context.Request.Headers[LysCryptoConstants.HeaderService].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(service)) service = defaultService;
            var timestamp = context.Request.Headers[LysCryptoConstants.HeaderTimestamp].FirstOrDefault() ?? "";
            var nonce = context.Request.Headers[LysCryptoConstants.HeaderNonce].FirstOrDefault() ?? "";
            var reqSign = context.Request.Headers[LysCryptoConstants.HeaderSign].FirstOrDefault();

            TRequest request;
            byte[] sessionKey;
            try
            {
                var plaintextBytes = keyRing.DecryptRequest(
                    service, clientPub, rawBody, timestamp, nonce, reqSign, out sessionKey);
                var json = Encoding.UTF8.GetString(plaintextBytes);
                request = HttpRequestBodyExtensions.DeserializeJson<TRequest>(json);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
            {
                await SendErrorEnvelope(context.Response, -1001, "invalid_lys_payload", envelopeField);
                return;
            }

            try
            {
                var result = await handler(request, context);
                var responseJson = AotJson.SerializeToUtf8Bytes(result, CamelJson);
                var (encryptedBase64, responseSign) = keyRing.EncryptResponse(
                    service, sessionKey, responseJson, timestamp, nonce);
                if (!string.IsNullOrEmpty(reqSign))
                    context.Response.Headers[LysCryptoConstants.HeaderSign] = responseSign;

                await SendEnvelope(context.Response, AotJson.SerializeToElement(encryptedBase64, ExactJson), nullMessage ? null : "", envelopeField);
            }
            catch (LysApiException ex)
            {
                await SendErrorEnvelope(context.Response, ex.Code, ex.Message, envelopeField);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sessionKey);
            }
            return;
        }

        TRequest plainRequest;
        try
        {
            plainRequest = HttpRequestBodyExtensions.DeserializeJson<TRequest>(rawBody);
        }
        catch (JsonException)
        {
            await SendErrorEnvelope(context.Response, -1001, "invalid_json", envelopeField);
            return;
        }

        TResponse plainResult;
        try
        {
            plainResult = await handler(plainRequest, context);
        }
        catch (LysApiException ex)
        {
            await SendErrorEnvelope(context.Response, ex.Code, ex.Message, envelopeField);
            return;
        }
        await SendEnvelope(context.Response, AotJson.SerializeToElement(plainResult, ExactJson), nullMessage ? null : "", envelopeField);
    }

    private static Task SendEnvelope(HttpResponse response, JsonElement? payload, string? message, string envelopeField)
    {
        if (string.Equals(envelopeField, "ret", StringComparison.Ordinal))
            return SendJson(response, new LysRetEnvelope { Code = 0, Message = message, Ret = payload });
        return SendJson(response, new LysDataEnvelope { Code = 0, Message = message, Data = payload });
    }

    private static Task SendErrorEnvelope(HttpResponse response, int code, string message, string envelopeField)
    {
        if (string.Equals(envelopeField, "ret", StringComparison.Ordinal))
            return SendJson(response, new LysRetEnvelope { Code = code, Message = message, Ret = null });
        return SendJson(response, new LysDataEnvelope { Code = code, Message = message, Data = null });
    }
}
