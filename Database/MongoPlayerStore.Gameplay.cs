using System.Globalization;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using SilverPalace.Game;
using SilverPalace.Game.Player;

namespace SilverPalace.Database;

public sealed partial class MongoPlayerStore : IGameplayStore
{
    public (PlayerView View, GameplayState? State) LoadGameplay(long player)
    {
        var doc = _players.Find(new BsonDocument("_id", player)).FirstOrDefault()
            ?? throw new RuleViolation("missing_player");
        return (View(player, doc), ReadGameplay(doc));
    }

    private static GameplayState? ReadGameplay(BsonDocument doc) =>
        doc.TryGetValue("gameplay", out var value)
            ? SilverPalace.Serialization.AotJson.Deserialize<GameplayState>(value.AsByteArray, SilverPalace.Serialization.AotJson.Exact)
                ?? throw new InvalidDataException("Invalid gameplay snapshot.")
            : null;

    public void SaveGameplay(PlayerView view, GameplayState state, IReadOnlyDictionary<uint, long> balances, RoleProfile? transition)
    {
        var match = new BsonDocument { { "_id", view.PlayerId }, { "revision", view.Revision } };
        var write = Builders<BsonDocument>.Update.Set("gameplay", SilverPalace.Serialization.AotJson.SerializeToUtf8Bytes(state, SilverPalace.Serialization.AotJson.Exact))
            .Set("updatedAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            .Inc("revision", 1L);
        if (transition != null)
            write = write.Set("map", checked((long)transition.MapId)).Set("worldMap", checked((long)transition.WorldMapId));
        foreach (var (id, amount) in balances)
        {
            var field = "inventory." + id.ToString(CultureInfo.InvariantCulture);
            write = amount == 0 ? write.Unset(field) : write.Set(field, amount);
        }
        if (_players.UpdateOne(match, write).MatchedCount != 1)
            throw new RuleViolation("revision_conflict");
    }
}
