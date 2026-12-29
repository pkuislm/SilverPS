using SilverPalace.Http.Models;
using SilverPalace.Http.Services;
using SilverPalace.Resource;

namespace SilverPalace.Http.Routes.Payment;

public sealed class QueryAllProductsRoute : LysRouteBase
{
    public static Task Handle(HttpContext context, LysKeyRing keyRing, SdkProductCatalog catalog) =>
        ExecuteLysAsync<QueryAllProductsRequest, QueryAllProductsResponse>(
            context,
            keyRing,
            LysCryptoConstants.PaymentService,
            (req, _) =>
            {
                var products = catalog.GetAll().Select(p => new PaymentProductDto
                {
                    GoodsId = p.GoodsId.ToString(),
                    SkuType = p.SkuType,
                    Currency = p.Currency,
                    Price = p.Price,
                    ShowPrice = p.ShowPrice
                }).ToList();

                return Task.FromResult(new QueryAllProductsResponse
                {
                    Version = catalog.Version,
                    Products = products,
                    CountryCode = string.IsNullOrWhiteSpace(req.CountryCode) ? "CN" : req.CountryCode.Trim()
                });
            },
            nullMessage: true);
}
