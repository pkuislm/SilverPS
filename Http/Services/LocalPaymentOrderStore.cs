using System.Collections.Concurrent;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SilverPalace.Http.Services;

public sealed record PaymentOrderRecord(
    string OrderId,
    string GameOrderId,
    string OrderToken,
    string SdkUid,
    long RoleId,
    string GoodsId,
    string Currency,
    string Price,
    string ChannelName,
    string Status,
    long CreatedAtMs,
    long UpdatedAtMs);

public sealed class LocalPaymentOrderStore
{
    private readonly IMongoCollection<BsonDocument> _orders;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, PaymentOrderRecord> _cache = new(StringComparer.Ordinal);
    private long _lastGameOrderId;

    public LocalPaymentOrderStore(IMongoDatabase database, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _orders = EnsureCollection(database, "payment_orders");
        _orders.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("gameOrderId"),
            new CreateIndexOptions { Name = "payment_orders_game_order_id_idx", Sparse = true }));
    }

    private static IMongoCollection<BsonDocument> EnsureCollection(IMongoDatabase database, string name)
    {
        try
        {
            database.CreateCollection(name);
        }
        catch (MongoCommandException ex) when (ex.Code == 48)
        {
        }
        return database.GetCollection<BsonDocument>(name);
    }

    public string NextGameOrderId(long roleId)
    {
        while (true)
        {
            var previous = Interlocked.Read(ref _lastGameOrderId);
            var candidate = Math.Max(
                (_clock.GetUtcNow().ToUnixTimeMilliseconds() << 16) | (roleId & 0xFFFF),
                previous + 1);
            if (Interlocked.CompareExchange(ref _lastGameOrderId, candidate, previous) == previous)
                return candidate.ToString();
        }
    }

    public async Task<PaymentOrderRecord> CreateGameOrderAsync(
        long roleId, string goodsId, string currency, string price, string channelName)
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var gameOrderId = NextGameOrderId(roleId);
        var orderId = CreateSdkOrderId();
        var record = new PaymentOrderRecord(
            OrderId: orderId,
            GameOrderId: gameOrderId,
            OrderToken: CreateOrderToken(),
            SdkUid: "",
            RoleId: roleId,
            GoodsId: goodsId,
            Currency: currency,
            Price: price,
            ChannelName: channelName,
            Status: "created",
            CreatedAtMs: nowMs,
            UpdatedAtMs: nowMs);
        await UpsertAsync(record);
        return record;
    }

    public async Task<PaymentOrderRecord> InitSdkOrderAsync(
        string? gameOrderId, string? sdkUid, string? roleIdText, string? goodsId,
        string? currency, string? price, string? channelName)
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (!string.IsNullOrWhiteSpace(gameOrderId))
        {
            var existing = await FindByGameOrderIdAsync(gameOrderId.Trim());
            if (existing is not null)
            {
                var updated = existing with
                {
                    SdkUid = string.IsNullOrWhiteSpace(sdkUid) ? existing.SdkUid : sdkUid.Trim(),
                    OrderToken = CreateOrderToken(),
                    Status = existing.Status == "paid" ? "paid" : "pending",
                    UpdatedAtMs = nowMs
                };
                await UpsertAsync(updated);
                return updated;
            }
        }

        _ = long.TryParse(roleIdText, out var roleId);
        var record = new PaymentOrderRecord(
            OrderId: CreateSdkOrderId(),
            GameOrderId: string.IsNullOrWhiteSpace(gameOrderId) ? NextGameOrderId(roleId) : gameOrderId.Trim(),
            OrderToken: CreateOrderToken(),
            SdkUid: sdkUid?.Trim() ?? "",
            RoleId: roleId,
            GoodsId: goodsId?.Trim() ?? "",
            Currency: string.IsNullOrWhiteSpace(currency) ? "CNY" : currency.Trim(),
            Price: string.IsNullOrWhiteSpace(price) ? "0.00" : price.Trim(),
            ChannelName: string.IsNullOrWhiteSpace(channelName) ? "he" : channelName.Trim(),
            Status: "pending",
            CreatedAtMs: nowMs,
            UpdatedAtMs: nowMs);
        await UpsertAsync(record);
        return record;
    }

    public async Task<PaymentOrderRecord?> UpdateStatusAsync(string orderId, string status)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return null;
        var existing = await FindAsync(orderId.Trim());
        if (existing is null) return null;
        var updated = existing with
        {
            Status = status,
            UpdatedAtMs = _clock.GetUtcNow().ToUnixTimeMilliseconds()
        };
        await UpsertAsync(updated);
        return updated;
    }

    public async Task<PaymentOrderRecord?> RefreshTokenAsync(string orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return null;
        var existing = await FindAsync(orderId.Trim());
        if (existing is null) return null;
        var updated = existing with
        {
            OrderToken = CreateOrderToken(),
            UpdatedAtMs = _clock.GetUtcNow().ToUnixTimeMilliseconds()
        };
        await UpsertAsync(updated);
        return updated;
    }

    public async Task<PaymentOrderRecord?> FindAsync(string orderId)
    {
        if (_cache.TryGetValue(orderId, out var cached)) return cached;
        var doc = await _orders.Find(Builders<BsonDocument>.Filter.Eq("_id", orderId)).FirstOrDefaultAsync();
        if (doc is null) return null;
        var rec = FromDocument(doc);
        _cache[rec.OrderId] = rec;
        return rec;
    }

    public async Task<PaymentOrderRecord?> FindByGameOrderIdAsync(string gameOrderId)
    {
        var cached = _cache.Values.FirstOrDefault(o =>
            string.Equals(o.GameOrderId, gameOrderId, StringComparison.Ordinal));
        if (cached is not null) return cached;
        var doc = await _orders.Find(Builders<BsonDocument>.Filter.Eq("gameOrderId", gameOrderId)).FirstOrDefaultAsync();
        if (doc is null) return null;
        var rec = FromDocument(doc);
        _cache[rec.OrderId] = rec;
        return rec;
    }

    public async Task<IReadOnlyList<PaymentOrderRecord>> CheckOrdersAsync(IEnumerable<string> orderIds)
    {
        var results = new List<PaymentOrderRecord>();
        foreach (var id in orderIds.Where(static x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
        {
            var found = await FindAsync(id.Trim()) ?? await FindByGameOrderIdAsync(id.Trim());
            if (found is not null) results.Add(found);
        }
        return results;
    }

    private async Task UpsertAsync(PaymentOrderRecord record)
    {
        _cache[record.OrderId] = record;
        var doc = new BsonDocument
        {
            { "_id", record.OrderId },
            { "gameOrderId", record.GameOrderId },
            { "orderToken", record.OrderToken },
            { "sdkUid", record.SdkUid },
            { "roleId", record.RoleId },
            { "goodsId", record.GoodsId },
            { "currency", record.Currency },
            { "price", record.Price },
            { "channelName", record.ChannelName },
            { "status", record.Status },
            { "createdAtMs", record.CreatedAtMs },
            { "updatedAtMs", record.UpdatedAtMs }
        };
        await _orders.ReplaceOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", record.OrderId),
            doc,
            new ReplaceOptions { IsUpsert = true });
    }

    private static PaymentOrderRecord FromDocument(BsonDocument d) => new(
        OrderId: d["_id"].AsString,
        GameOrderId: d.GetValue("gameOrderId", "").AsString,
        OrderToken: d.GetValue("orderToken", "").AsString,
        SdkUid: d.GetValue("sdkUid", "").AsString,
        RoleId: d.GetValue("roleId", 0L).ToInt64(),
        GoodsId: d.GetValue("goodsId", "").AsString,
        Currency: d.GetValue("currency", "CNY").AsString,
        Price: d.GetValue("price", "0.00").AsString,
        ChannelName: d.GetValue("channelName", "he").AsString,
        Status: d.GetValue("status", "pending").AsString,
        CreatedAtMs: d.GetValue("createdAtMs", 0L).ToInt64(),
        UpdatedAtMs: d.GetValue("updatedAtMs", 0L).ToInt64());

    private static string CreateSdkOrderId() =>
        $"SP{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}{Random.Shared.Next(1000, 9999)}";

    private static string CreateOrderToken() => Guid.NewGuid().ToString("N");
}
