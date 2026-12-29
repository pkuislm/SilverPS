using System.Globalization;
using MongoDB.Bson;
using MongoDB.Driver;
using SilverPalace.Game;
using SilverPalace.Game.Inventory;
using SilverPalace.Game.Player;

namespace SilverPalace.Database;

public sealed partial class MongoPlayerStore : IPlayerStore, IRoleStore
{
    private static readonly TransactionOptions Transaction = new(
        readConcern: ReadConcern.Snapshot,
        readPreference: ReadPreference.Primary,
        writeConcern: WriteConcern.WMajority);

    private readonly IMongoCollection<BsonDocument> _players;
    private readonly IMongoCollection<BsonDocument> _operations;
    private readonly string _resourceHash;

    public MongoPlayerStore(IMongoDatabase database, string resourceHash)
    {
        _resourceHash = resourceHash;
        _players = EnsureCollection(database, "players");
        _operations = EnsureCollection(database, "operations");
        var keys = Builders<BsonDocument>.IndexKeys;
        // Existing HTTP-only player documents have no account and remain independent.
        _players.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(keys.Ascending("account"),
            new CreateIndexOptions { Unique = true, Sparse = true }));
        _operations.Indexes.CreateMany(new[]
        {
            new CreateIndexModel<BsonDocument>(keys.Ascending("player").Ascending("operation"),
                new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("player").Ascending("revision"),
                new CreateIndexOptions { Unique = true })
        });
    }

    private static IMongoCollection<BsonDocument> EnsureCollection(IMongoDatabase database, string name)
    {
        try
        {
            database.CreateCollection(name);
        }
        catch (MongoCommandException ex) when (ex.Code == 48) // NamespaceExists, including concurrent startup.
        {
        }
        return database.GetCollection<BsonDocument>(name);
    }

    public PlayerView Load(long playerId, bool create)
    {
        var filter = new BsonDocument("_id", playerId);
        if (create)
        {
            var initial = Builders<BsonDocument>.Update
                .SetOnInsert("revision", 0L)
                .SetOnInsert("inventory", new BsonDocument());
            try
            {
                _players.UpdateOne(filter, initial, new UpdateOptions { IsUpsert = true });
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // Another instance may have inserted this _id concurrently. Confirm it below.
                var existing = _players.Find(filter).FirstOrDefault();
                if (existing is null) throw;
                return View(playerId, existing);
            }
        }

        var player = _players.Find(filter).FirstOrDefault() ?? throw new RuleViolation("missing_player");
        return View(playerId, player);
    }

    private static PlayerView View(long playerId, BsonDocument player)
    {
        var items = new SortedDictionary<uint, long>();
        foreach (var item in player["inventory"].AsBsonDocument)
            items.Add(uint.Parse(item.Name, NumberStyles.None, CultureInfo.InvariantCulture), item.Value.AsInt64);
        return new PlayerView(playerId, player["revision"].AsInt64, items);
    }

    public Receipt Apply(long playerId, InventoryChange request, Func<long, long> changeQuantity)
    {
        var operation = request.OperationId.ToString("N");
        var key = request.ItemId.ToString(CultureInfo.InvariantCulture);
        using var session = _players.Database.Client.StartSession();
        return session.WithTransaction((tx, token) =>
        {
            // A retry must return the original receipt even after later operations have committed.
            var identity = new BsonDocument { { "player", playerId }, { "operation", operation } };
            var prior = _operations.Find(tx, identity).FirstOrDefault(token);
            if (prior is not null)
            {
                var revision = prior["revision"].AsInt64;
                if (request.ExpectedRevision != revision - 1 || request.ItemId != prior["item"].AsInt64 ||
                    request.Delta != prior["delta"].AsInt32)
                    throw new RuleViolation("operation_conflict");
                return new Receipt(request.OperationId, request.ItemId, prior["quantity"].AsInt64, revision, true);
            }

            var player = _players.Find(tx, new BsonDocument("_id", playerId)).FirstOrDefault(token)
                ?? throw new RuleViolation("missing_player");
            var current = player["revision"].AsInt64;
            if (current != request.ExpectedRevision) throw new RuleViolation("revision_conflict");

            var inventory = player["inventory"].AsBsonDocument;
            var updated = changeQuantity(inventory.TryGetValue(key, out var value) ? value.AsInt64 : 0L);
            if (updated < 0) throw new RuleViolation("insufficient_items");
            var next = checked(current + 1);
            var match = new BsonDocument { { "_id", playerId }, { "revision", current } };
            var field = "inventory." + key;
            var write = Builders<BsonDocument>.Update.Set("revision", next);
            write = updated == 0 ? write.Unset(field) : write.Set(field, updated);

            // Writing the player first makes concurrent transactions contend on the same document.
            // WithTransaction can then retry with a fresh snapshot and recheck the receipt.
            if (_players.UpdateOne(tx, match, write, cancellationToken: token).MatchedCount != 1)
                throw new RuleViolation("revision_conflict");

            _operations.InsertOne(tx, new BsonDocument
            {
                { "player", playerId },
                { "operation", operation },
                { "item", (long)request.ItemId },
                { "delta", request.Delta },
                { "revision", next },
                { "quantity", updated },
                { "resource_hash", _resourceHash },
                { "created_utc", DateTime.UtcNow }
            }, cancellationToken: token);
            return new Receipt(request.OperationId, request.ItemId, updated, next, false);
        }, Transaction);
    }
}
