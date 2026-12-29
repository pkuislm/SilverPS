using System.Globalization;
using MongoDB.Bson;
using MongoDB.Driver;
using SilverPalace.Database;
using SilverPalace.Game;
using SilverPalace.Game.Inventory;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Resource;
using Pb.Resource;

if (args.Length != 1) throw new ArgumentException("Supply the path to a resource snapshot.");
await CoreChecks.Run();
Console.WriteLine("PASS  FIFO, overload, shutdown, session replacement, expiry, stale moves");
await CaptureChecks.Run();
Console.WriteLine("PASS  Lys capture: fresh P-256/GCM/HMAC sessions, signing, proxy records, rejection and retention");
await TableChecks.Run(args[0]);
Console.WriteLine("PASS  TableManager preload, concurrent lazy reads, typed fields, indexes and 64-bit IDs");
var resources = ResourceCatalog.Load(args[0]);
var items = resources.Tables.Rows<P_ItemTable>();
var item = items.First(i => i.HoldLimit is >= 5 and < int.MaxValue);
var unknown = uint.MaxValue;
while (resources.Tables.TryGet<P_ItemTable>(unknown, out _)) unknown--;
Console.WriteLine($"PASS  {resources.Version}: {items.Count} items, {resources.MessageCount} messages, {resources.Commands.Count} command IDs");

var data = Directory.CreateTempSubdirectory("palace-checks-");
try
{
    using var initialMongo = MongoRuntime.Start(data.FullName, port: 0);
    var db = initialMongo.Database;
    var port = db.Client.Settings.Server.Port;
    var networkRole = await NetworkChecks.Run(resources, new MongoPlayerStore(db, resources.ContentHash));
    Console.WriteLine("PASS  SilverNet handshake, ping/pong, Pak, account, role, map, snapshots, takeover and shutdown");
    Console.WriteLine("PASS  Quests through 11003, branches, guide draw, café, clues and level rewards");
    Console.WriteLine("PASS  Characters, motive growth and decomposition, normal and trial teams");
    await DispatchHttpChecks.Run(resources, db, args[0], data.FullName);
    Console.WriteLine("PASS  HTTP dispatch, Lys P-256 routes, ES256 JWT, relations, server_info, products, orders and bans");
    await ReplayChecks.Run(resources, db);
    Console.WriteLine("PASS  Official capture parity handlers (31 commands + 27 battle rows) and isolated replay engine");
    IPlayerStore NewStore() => new MongoPlayerStore(db, resources.ContentHash);
    PlayerService Create(PlayerDispatcher queue, IPlayerStore? store = null) => new(queue,
        store ?? NewStore(), resources.Tables, new WorldSessions(TimeProvider.System));

    var first = new InventoryChange(Guid.NewGuid(), item.ID, 3, 0);
    const long player = 9001;
    await using (var queue = new PlayerDispatcher())
    {
        var service = Create(queue);
        await Reject("missing_player", service.Inspect(player));
        var initial = await service.Join(player);
        Assert(initial.Player.Revision == 0 && initial.Player.Inventory.Count == 0, "new player");
        var applied = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => service.AdjustInventory(player, first)));
        Assert(applied.Count(r => !r.Replayed) == 1 && applied.All(r => r.Quantity == 3 && r.Revision == 1),
            "same operation applied more than once");
        await Reject("operation_conflict", service.AdjustInventory(player, first with { Delta = 2 }));
        Task<Receipt> Submit(int delta, uint id) =>
            service.AdjustInventory(player, new InventoryChange(Guid.NewGuid(), id, delta, 1));
        await Reject("unknown_item", Submit(1, unknown));
        await Reject("hold_limit", Submit((int)item.HoldLimit, item.ID));
        await Reject("insufficient_items", Submit(-4, item.ID));
        var accepted = Submit(-1, item.ID);
        var stale = Submit(-1, item.ID);
        Assert((await accepted).Quantity == 2, "rejected operations mutated inventory");
        await Reject("revision_conflict", stale);
        await service.Join(player + 1);
        Assert(!(await service.AdjustInventory(player + 1, first)).Replayed, "operation leaked to another player");
    }
    initialMongo.Dispose();
    using var reopened = MongoRuntime.Start(data.FullName, port);
    db = reopened.Database;
    await NetworkChecks.VerifyRestart(resources, new MongoPlayerStore(db, resources.ContentHash), networkRole);
    Console.WriteLine("PASS  MongoDB restart, chapter 11009/11004, case 1003, savepoint and login recovery");
    var players = db.GetCollection<BsonDocument>("players");
    var operations = db.GetCollection<BsonDocument>("operations");
    await using (var queue = new PlayerDispatcher())
    {
        var service = Create(queue);
        var saved = await service.Inspect(player);
        Assert(saved.Inventory[item.ID] == 2 && saved.Revision == 2, "restart lost a write");
        Assert(await service.AdjustInventory(player, first) is { Replayed: true, Quantity: 3, Revision: 1 },
            "restart lost the original receipt");

        // Reject just this receipt on the server, after the inventory write.
        var remove = new InventoryChange(Guid.NewGuid(), item.ID, -2, 2);
        var operation = remove.OperationId.ToString("N");
        using var collections = db.ListCollections(new ListCollectionsOptions
        {
            Filter = new BsonDocument("name", "operations")
        });
        var previous = collections.Single()["options"].AsBsonDocument.GetValue("validator", new BsonDocument());
        void SetValidator(BsonValue validator) => db.RunCommand<BsonDocument>(new BsonDocument
        {
            { "collMod", "operations" }, { "validator", validator }
        });
        SetValidator(new BsonDocument("operation", new BsonDocument("$ne", operation)));
        try
        {
            await service.AdjustInventory(player, remove);
            throw new Exception("receipt failure was hidden");
        }
        catch (MongoWriteException e) when (e.WriteError?.Code == 121) { }
        catch (MongoCommandException e) when (e.Code == 121) { }
        finally { SetValidator(previous); }

        var after = players.Find(new BsonDocument("_id", player)).Single();
        var key = item.ID.ToString(CultureInfo.InvariantCulture);
        Assert(after["inventory"][key].ToInt64() == 2 && after["revision"].AsInt64 == 2,
            "failed receipt left a partial player write");
        var filter = new BsonDocument { { "player", player }, { "operation", operation } };
        Assert(operations.CountDocuments(filter) == 0, "failed receipt persisted");
        Assert(await service.AdjustInventory(player, remove) is { Replayed: false, Revision: 3, Quantity: 0 },
            "retry after rollback did not commit");
        var committed = operations.Find(filter).Single();
        Assert(committed["revision"].AsInt64 == 3 && committed["resource_hash"].AsString == resources.ContentHash,
            "retry receipt lost its revision or resource snapshot");
        Assert((await service.Inspect(player)).Inventory.Count == 0, "zero balance entry was retained");
    }
    Console.WriteLine("PASS  MongoDB replay, conflict, limits, player isolation, mongod restart, rollback, retry");

    const long shared = player + 2;
    await using var left = new PlayerDispatcher();
    await using var right = new PlayerDispatcher();
    using (var race = new ConcurrentStore(NewStore()))
    {
        var a = Create(left, race);
        var b = Create(right, race);
        await a.Join(shared);
        var duplicate = new InventoryChange(Guid.NewGuid(), item.ID, 1, 0);
        var both = await Task.WhenAll(a.AdjustInventory(shared, duplicate), b.AdjustInventory(shared, duplicate));
        Assert(both.Count(r => !r.Replayed) == 1 && both.All(r => r is { Quantity: 1, Revision: 1 }),
            "concurrent replay committed twice or lost the original receipt");
    }
    using (var race = new ConcurrentStore(NewStore()))
    {
        var a = Create(left, race);
        var b = Create(right, race);
        var one = new InventoryChange(Guid.NewGuid(), item.ID, 1, 1);
        var two = new InventoryChange(Guid.NewGuid(), item.ID, 2, 1);
        var writes = await Task.WhenAll(TryWrite(a.AdjustInventory(shared, one)),
            TryWrite(b.AdjustInventory(shared, two)));
        Assert(writes.Count(r => r is null) == 1 && writes.Any(r => r is { Revision: 2, Replayed: false }),
            "two requests committed at the same expected revision");
        var retry = (writes[0] is null ? one : two) with { ExpectedRevision = 2 };
        Assert(await a.AdjustInventory(shared, retry) is { Revision: 3, Quantity: 4, Replayed: false },
            "conflicting request did not retry cleanly");
        Assert(await b.AdjustInventory(shared, retry) is { Revision: 3, Quantity: 4, Replayed: true },
            "another dispatcher could not replay the retry");
        var final = await b.Inspect(shared);
        Assert(final.Inventory[item.ID] == 4 && final.Revision == 3 &&
            operations.CountDocuments(new BsonDocument("player", shared)) == 3,
            "concurrent updates left inconsistent state");
    }
    Console.WriteLine("PASS  MongoDB concurrent replay, revision conflict and retry across dispatchers");
}
finally
{
    data.Delete(recursive: true); // Only the directory returned by CreateTempSubdirectory above.
}

static async Task<Receipt?> TryWrite(Task<Receipt> write)
{
    try { return await write; }
    catch (RuleViolation e) when (e.Code == "revision_conflict") { return null; }
}

static async Task Reject(string code, Task operation)
{
    try { await operation; }
    catch (RuleViolation e) when (e.Code == code) { return; }
    throw new Exception($"Expected rejection: {code}");
}

static void Assert(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

// Both transactions must read the same revision before either may write.
// Automatic MongoDB transaction retries must not wait for a third participant.
internal sealed class ConcurrentStore(IPlayerStore store) : IPlayerStore, IDisposable
{
    private readonly Barrier _barrier = new(2);
    private int _calls;

    public PlayerView Load(long playerId, bool create) => store.Load(playerId, create);

    public Receipt Apply(long playerId, InventoryChange request, Func<long, long> changeQuantity) =>
        store.Apply(playerId, request, current =>
        {
            if (Interlocked.Increment(ref _calls) <= 2 && !_barrier.SignalAndWait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Second dispatcher did not reach the transaction barrier");
            return changeQuantity(current);
        });

    public void Dispose() => _barrier.Dispose();
}
