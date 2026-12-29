using System.Text.Json.Serialization;

namespace SilverPalace.Http.Models;

public sealed class QueryAllProductsRequest
{
    public string? AppId { get; set; }
    public string? GamePlatform { get; set; }
    public string? PackageName { get; set; }
    public string? SdkUid { get; set; }
    public string? CountryCode { get; set; }
    public int Version { get; set; }
}

public sealed class QueryAllProductsResponse
{
    [JsonPropertyName("version")] public int Version { get; set; } = 10;
    [JsonPropertyName("products")] public List<PaymentProductDto> Products { get; set; } = [];
    [JsonPropertyName("countryCode")] public string CountryCode { get; set; } = "CN";
}

public sealed class PaymentProductDto
{
    [JsonPropertyName("goodsId")] public string GoodsId { get; set; } = "";
    [JsonPropertyName("skuType")] public string SkuType { get; set; } = "comsubables";
    [JsonPropertyName("currency")] public string Currency { get; set; } = "CNY";
    [JsonPropertyName("price")] public string Price { get; set; } = "0.00";
    [JsonPropertyName("showPrice")] public string ShowPrice { get; set; } = "￥0.00";
}

public sealed class PaymentInitOrderRequest
{
    public string? GoodsId { get; set; }
    public string? Price { get; set; }
    public string? Currency { get; set; }
    public string? GameOrderId { get; set; }
    public string? SdkUid { get; set; }
    public string? RoleId { get; set; }
    public string? ChannelName { get; set; }
}

public sealed class PaymentInitOrderResponse
{
    [JsonPropertyName("orderId")] public string OrderId { get; set; } = "";
    [JsonPropertyName("gameOrderId")] public string GameOrderId { get; set; } = "";
    [JsonPropertyName("orderToken")] public string OrderToken { get; set; } = "";
    [JsonPropertyName("goodsId")] public string GoodsId { get; set; } = "";
    [JsonPropertyName("currency")] public string Currency { get; set; } = "CNY";
    [JsonPropertyName("price")] public string Price { get; set; } = "0.00";
    [JsonPropertyName("status")] public string Status { get; set; } = "pending";
}

public sealed class PaymentPayRequest
{
    public string? OrderId { get; set; }
    public string? Extend { get; set; }
}

public sealed class PaymentOrderCheckRequest
{
    public List<string>? OrderIds { get; set; }
}

public sealed class PaymentOrderTokenRequest
{
    public string? OrderId { get; set; }
    public string? ChannelName { get; set; }
}
