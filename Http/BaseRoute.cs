using System.Text;
using SilverPalace.Serialization;

namespace SilverPalace.Http;

public abstract class BaseRoute
{
    internal static readonly AppJsonContext CamelJson = AotJson.Camel;
    internal static readonly AppJsonContext ExactJson = AotJson.Exact;

    internal static async Task SendJson<T>(HttpResponse response, T data, int statusCode = 200,
        AppJsonContext? context = null)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        var payload = AotJson.SerializeToUtf8Bytes(data, context ?? ExactJson);
        response.ContentLength = payload.Length;
        await response.Body.WriteAsync(payload, response.HttpContext.RequestAborted);
    }

    protected static async Task SendText(HttpResponse response, string data, int statusCode = 200,
        string contentType = "text/plain; charset=utf-8")
    {
        response.StatusCode = statusCode;
        response.ContentType = contentType;
        var payload = Encoding.UTF8.GetBytes(data);
        response.ContentLength = payload.Length;
        await response.Body.WriteAsync(payload, response.HttpContext.RequestAborted);
    }

    protected static Task SendNoContent(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }
}
