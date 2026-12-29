using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Constraints;
using Microsoft.Extensions.DependencyInjection;

namespace SilverPalace.Serialization;

/// <summary>Uses only source-generated contracts; unknown runtime types fail loudly instead of using reflection.</summary>
public static class AotJson
{
    internal static readonly AppJsonContext Exact = Create(camel: false, indented: false);
    internal static readonly AppJsonContext ExactIndented = Create(camel: false, indented: true);
    internal static readonly AppJsonContext Camel = Create(camel: true, indented: false);
    internal static readonly AppJsonContext CamelIndented = Create(camel: true, indented: true);

    private static AppJsonContext Create(bool camel, bool indented) => new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = camel ? JsonNamingPolicy.CamelCase : null,
        WriteIndented = indented,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    internal static JsonTypeInfo<T> TypeInfo<T>(AppJsonContext? context = null) =>
        (JsonTypeInfo<T>)((context ?? Exact).GetTypeInfo(typeof(T))
            ?? throw new NotSupportedException($"Missing generated JSON contract for {typeof(T)}"));

    internal static string Serialize<T>(T value, AppJsonContext? context = null) =>
        JsonSerializer.Serialize(value, TypeInfo<T>(context));

    internal static byte[] SerializeToUtf8Bytes<T>(T value, AppJsonContext? context = null) =>
        JsonSerializer.SerializeToUtf8Bytes(value, TypeInfo<T>(context));

    internal static JsonElement SerializeToElement<T>(T value, AppJsonContext? context = null) =>
        JsonSerializer.SerializeToElement(value, TypeInfo<T>(context));

    internal static Task SerializeAsync<T>(Stream stream, T value, AppJsonContext? context = null, CancellationToken cancellationToken = default) =>
        JsonSerializer.SerializeAsync(stream, value, TypeInfo<T>(context), cancellationToken);

    internal static T? Deserialize<T>(string json, AppJsonContext? context = null) =>
        JsonSerializer.Deserialize(json, TypeInfo<T>(context));

    internal static T? Deserialize<T>(ReadOnlySpan<byte> utf8Json, AppJsonContext? context = null) =>
        JsonSerializer.Deserialize(utf8Json, TypeInfo<T>(context));

    internal static IResult JsonResult<T>(T value, int statusCode = StatusCodes.Status200OK, AppJsonContext? context = null) =>
        Results.Json(value, TypeInfo<T>(context ?? Camel), statusCode: statusCode);

    public static void ConfigureHttp(IServiceCollection services)
    {
        services.Configure<RouteOptions>(options =>
            options.SetParameterPolicy<RegexInlineRouteConstraint>("regex"));
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNameCaseInsensitive = true;
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
            options.SerializerOptions.TypeInfoResolver = AppJsonContext.Default;
        });
    }
}
