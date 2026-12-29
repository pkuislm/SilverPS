using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Resource;

namespace SilverPalace.Http.Routes.Payment;

public sealed class PaymentOrderRoutes : LysRouteBase
{
    public static Task InitOrder(
        HttpContext context, LysKeyRing keyRing, LocalPaymentOrderStore orders, SdkProductCatalog catalog) =>
        ExecuteLysAsync<PaymentInitOrderRequest, PaymentInitOrderResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            async (req, _) =>
            {
                var currency = string.IsNullOrWhiteSpace(req.Currency) ? "CNY" : req.Currency.Trim();
                var price = string.IsNullOrWhiteSpace(req.Price) ? "0.00" : req.Price.Trim();
                if (catalog.TryGet(req.GoodsId, out var product))
                {
                    currency = product.Currency;
                    price = product.Price;
                }

                var record = await orders.InitSdkOrderAsync(
                    req.GameOrderId, req.SdkUid, req.RoleId, req.GoodsId, currency, price, req.ChannelName);
                return new PaymentInitOrderResponse
                {
                    OrderId = record.OrderId,
                    GameOrderId = record.GameOrderId,
                    OrderToken = record.OrderToken,
                    GoodsId = record.GoodsId,
                    Currency = record.Currency,
                    Price = record.Price,
                    Status = record.Status
                };
            },
            nullMessage: true);

    public static Task PayOrder(HttpContext context, LysKeyRing keyRing, LocalPaymentOrderStore orders) =>
        ExecuteLysAsync<PaymentPayRequest, PaymentPayResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            async (req, _) =>
            {
                var updated = await orders.UpdateStatusAsync(req.OrderId ?? "", "paid");
                return new PaymentPayResponse(
                    updated?.OrderId ?? req.OrderId ?? "",
                    updated?.Status ?? "not_found",
                    updated?.Status == "paid");
            },
            nullMessage: true);

    public static Task CheckOrders(HttpContext context, LysKeyRing keyRing, LocalPaymentOrderStore orders) =>
        ExecuteLysAsync<PaymentOrderCheckRequest, PaymentOrderCheckResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            async (req, _) =>
            {
                var found = await orders.CheckOrdersAsync(req.OrderIds ?? []);
                return new PaymentOrderCheckResponse(
                    found.Select(static o => new PaymentCheckedOrderItem(
                        o.OrderId, o.GameOrderId, o.GoodsId, o.Currency, o.Price, o.Status)).ToArray());
            },
            nullMessage: true);

    public static Task RefreshOrderToken(HttpContext context, LysKeyRing keyRing, LocalPaymentOrderStore orders) =>
        ExecuteLysAsync<PaymentOrderTokenRequest, PaymentOrderTokenResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            async (req, _) =>
            {
                var updated = await orders.RefreshTokenAsync(req.OrderId ?? "");
                return new PaymentOrderTokenResponse(
                    updated?.OrderId ?? req.OrderId ?? "",
                    updated?.OrderToken ?? "");
            },
            nullMessage: true);

    public static Task ActionPost(
        HttpContext context, LysKeyRing keyRing, LocalPaymentOrderStore orders, string action) =>
        ExecuteLysAsync<PaymentPayRequest, PaymentActionPostResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            async (req, _) =>
            {
                var status = string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase)
                    ? "cancelled"
                    : "failed";
                var updated = await orders.UpdateStatusAsync(req.OrderId ?? "", status);
                return new PaymentActionPostResponse(
                    updated?.OrderId ?? req.OrderId ?? "",
                    updated?.Status ?? status);
            },
            nullMessage: true);

    public static Task ActionGet(HttpContext context, string action) =>
        SendJson(context.Response, new LysDataEnvelope
        {
            Code = 0,
            Message = null,
            Data = SilverPalace.Serialization.AotJson.SerializeToElement(
                new PaymentActionGetData(action, "ok"), CamelJson)
        });
}
