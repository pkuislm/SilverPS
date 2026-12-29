using System.Text;
using System.Text.Json;

namespace SilverPalace.Http;

public static class HttpRequestBodyExtensions
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<string> ReadBodyTextAsync(this HttpRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Body == Stream.Null) return "";
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
            leaveOpen: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    public static async Task<string?> ReadFormFieldAsync(this HttpRequest request, string key,
        CancellationToken cancellationToken = default)
    {
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(cancellationToken);
            if (form.TryGetValue(key, out var val) && val.Count > 0)
                return val[0];
        }

        var body = await request.ReadBodyTextAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body)) return null;
        var prefix = key + "=";
        foreach (var part in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[prefix.Length..].Replace('+', ' '));
        }
        return null;
    }

    public static T DeserializeJson<T>(string json) where T : new()
    {
        if (string.IsNullOrWhiteSpace(json)) return new T();
        return SilverPalace.Serialization.AotJson.Deserialize<T>(json, SilverPalace.Serialization.AotJson.Exact) ?? new T();
    }
}
