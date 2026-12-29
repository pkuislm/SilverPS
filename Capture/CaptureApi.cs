#nullable enable

using SilverPalace.Http.Models;
using SilverPalace.Serialization;
using Microsoft.AspNetCore.Http.Features;

namespace SilverPalace.Capture;

public static class CaptureApi
{
    private static readonly string[] Methods =
        [HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete,
         HttpMethods.Head, HttpMethods.Options];
    private static readonly HashSet<string> SkippedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer",
        "Transfer-Encoding", "Upgrade", "Content-Length", "Content-Encoding", "Content-Type",
        "Date", "Server",
    };

    public static void MapCaptureApi(this WebApplication app)
    {
        var api = app.MapGroup("/capture/api");
        api.MapGet("/routes", (LysCaptureService service) =>
            Results.Ok(new CaptureRoutesResponse(service.GetRoutes())));
        api.MapGet("/records", async (
            int? limit, int? offset, string? route, string? outcome,
            CaptureStore store, CancellationToken token) =>
        {
            var records = await store.ListAsync(limit ?? 50, offset ?? 0, route, outcome, token);
            return Results.Ok(new CaptureRecordsResponse(records));
        });
        api.MapGet("/records/{id}", async (string id, CaptureStore store, CancellationToken token) =>
            await store.GetAsync(id, token) is { } record
                ? Results.Ok(record)
                : AotJson.JsonResult(new ApiErrorResponse("capture_not_found"), StatusCodes.Status404NotFound));
        api.MapPost("/records/clear", async (CaptureStore store, CancellationToken token) =>
        {
            await store.ClearAsync(token);
            return Results.Ok(new CaptureClearResponse(true));
        });

        MapProxy(app, "/capture/raw/{route}/{**path}", raw: true);
        MapProxy(app, "/capture/{route}/{**path}", raw: false);
    }

    private static void MapProxy(WebApplication app, string pattern, bool raw)
    {
        app.MapMethods(pattern, Methods, async (
            HttpContext context, string route, string? path, LysCaptureService service) =>
        {
            if (!service.HasRoute(route))
            {
                await AotJson.JsonResult(
                    new ApiErrorResponse("unknown_capture_route", $"Unknown capture route '{route}'."),
                    StatusCodes.Status404NotFound).ExecuteAsync(context);
                return;
            }

            byte[]? body;
            try
            {
                body = await ReadBodyAsync(context, service.MaxRequestBytes, context.RequestAborted);
            }
            catch (BodyTooLargeException)
            {
                await AotJson.JsonResult(
                    new ApiErrorResponse(
                        "capture_request_too_large",
                        $"The capture request exceeds Capture:MaxRequestBytes ({service.MaxRequestBytes})."),
                    StatusCodes.Status413PayloadTooLarge).ExecuteAsync(context);
                return;
            }

            var inbound = new CaptureInboundRequest
            {
                Method = context.Request.Method,
                Url = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}" +
                      $"{context.Request.Path}{context.Request.QueryString}",
                PathAndQuery = "/" + (path ?? "").TrimStart('/') + context.Request.QueryString.Value,
                Headers = ReadHeaders(context.Request.Headers),
                Body = body,
            };

            CaptureProxyResult result = await service.ProxyAsync(route, inbound, raw, context.RequestAborted);
            await WriteResultAsync(context, result);
        });
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext context, int max, CancellationToken token)
    {
        IHttpMaxRequestBodySizeFeature? feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = max;
        if (context.Request.ContentLength is long length && length > max)
            throw new BodyTooLargeException();

        using var memory = new MemoryStream();
        byte[] buffer = new byte[81920];
        while (true)
        {
            int read = await context.Request.Body.ReadAsync(buffer, token);
            if (read == 0) break;
            if (memory.Length + read > max) throw new BodyTooLargeException();
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static List<CapturedHeader> ReadHeaders(IHeaderDictionary headers)
    {
        var result = new List<CapturedHeader>();
        foreach (var header in headers)
            foreach (string? value in header.Value)
                result.Add(new CapturedHeader(header.Key, value ?? ""));
        return result;
    }

    private static async Task WriteResultAsync(HttpContext context, CaptureProxyResult result)
    {
        context.Response.StatusCode = result.StatusCode;
        context.Response.Headers.CacheControl = "no-store";
        if (result.CaptureId.Length > 0)
            context.Response.Headers["X-Palace-Capture-Id"] = result.CaptureId;

        if (result.FromUpstreamWire)
        {
            foreach (CapturedHeader header in result.UpstreamHeaders)
            {
                if (SkippedResponseHeaders.Contains(header.Name)) continue;
                context.Response.Headers.Append(header.Name, header.Value);
            }
        }
        context.Response.ContentType = result.ContentType;
        context.Response.ContentLength = result.Body.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
            await context.Response.Body.WriteAsync(result.Body, context.RequestAborted);
    }

    private sealed class BodyTooLargeException : Exception;
}
