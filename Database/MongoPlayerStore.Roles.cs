using System.Globalization;
using MongoDB.Bson;
using MongoDB.Driver;
using SilverPalace.Game;
using SilverPalace.Game.Player;

namespace SilverPalace.Database;

public sealed partial class MongoPlayerStore
{
    public async Task<long?> FindRoleAsync(string account)
    {
        var owner = await _players.Find(new BsonDocument("account", account))
            .Project(new BsonDocument("_id", 1)).FirstOrDefaultAsync();
        return owner?["_id"].AsInt64;
    }

    public async Task<PassportRoleSummary?> FindRoleSummaryAsync(IReadOnlyList<string> candidateAccounts)
    {
        var keys = candidateAccounts
            .Where(static k => !string.IsNullOrWhiteSpace(k))
            .Select(static k => k.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (keys.Length == 0) return null;

        var doc = await _players.Find(Builders<BsonDocument>.Filter.In("account", keys))
            .FirstOrDefaultAsync();
        if (doc is null) return null;

        var id = doc["_id"].AsInt64;
        var account = doc.GetValue("account", "").AsString;
        var name = doc.GetValue("name", "").AsString;
        var secondName = doc.GetValue("secondName", "").AsString;
        var gender = doc.GetValue("gender", 0).ToInt32();
        var level = ReadGameplay(doc)?.TeamLevel ?? 1u;
        var updatedAtMs = doc.TryGetValue("updatedAtMs", out var updated)
            ? updated.ToInt64()
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new PassportRoleSummary(id, account, name, secondName, gender, level, updatedAtMs);
    }

    public async Task<long> CreateRoleAsync(string account, string name, string secondName, ulong mapId,
        IReadOnlyDictionary<uint, uint> inventory)
    {
        var items = new BsonDocument();
        foreach (var (item, quantity) in inventory)
            items.Add(item.ToString(CultureInfo.InvariantCulture), (long)quantity);

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // The account and its starting items become visible in the same insert.
        // Never attach an account to an existing development player.
        for (var attempt = 0; ; attempt++)
        {
            var id = Random.Shared.NextInt64(1_000_000_000, 10_000_000_000);
            var player = new BsonDocument
            {
                { "_id", id }, { "account", account }, { "revision", 0L }, { "inventory", items },
                { "name", name }, { "secondName", secondName }, { "gender", 0 },
                { "map", checked((long)mapId) }, { "worldMap", 0L }, { "lastLoginDay", 0 },
                { "updatedAtMs", nowMs }
            };
            try
            {
                await _players.InsertOneAsync(player);
                return id;
            }
            catch (MongoWriteException e) when (e.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                if (await FindRoleAsync(account) is long existing) return existing;
                if (attempt >= 3) throw;
            }
        }
    }

    public (RoleProfile Profile, ulong Savepoint) Login(string account, long id, int day)
    {
        var owner = new BsonDocument { { "_id", id }, { "account", account } };
        var previous = _players.FindOneAndUpdate(owner, Builders<BsonDocument>.Update
            .Set("lastLoginDay", day)
            .Set("updatedAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
            ?? throw new RuleViolation("missing_player");
        var profile = new RoleProfile(id, previous["name"].AsString, previous["secondName"].AsString,
            previous["gender"].AsInt32, checked((ulong)previous["map"].AsInt64),
            checked((ulong)previous["worldMap"].AsInt64), previous["lastLoginDay"].AsInt32);
        return (profile, ReadGameplay(previous)?.CurrentSavepoint ?? 0);
    }

    public void InitializeName(long id, string name, string secondName, int gender)
    {
        var filter = new BsonDocument { { "_id", id }, { "gender", 0 } };
        var update = Builders<BsonDocument>.Update.Set("name", name).Set("secondName", secondName)
            .Set("gender", gender)
            .Set("updatedAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (_players.UpdateOne(filter, update).MatchedCount != 1)
            throw new RuleViolation("already_named");
    }
}
