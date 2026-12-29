using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;
using SilverPalace.Database;
using SilverPalace.Network;

namespace SilverPalace.Admin;

public sealed record AdminBackupSummary(
    string Id,
    DateTimeOffset CreatedAt,
    string Scope,
    string? AccountId,
    int AccountCount,
    int PlayerCount,
    long SizeBytes);

public sealed record AdminRestoreResult(
    string Id,
    int RestoredAccounts,
    int RestoredPlayers,
    int KickedConnections);

public sealed record AdminResetResult(
    string AccountId,
    int DeletedPlayers,
    int KickedConnections);

public sealed partial class AdminBackups
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonWriterSettings CanonicalJson = new()
    {
        OutputMode = JsonOutputMode.CanonicalExtendedJson
    };

    private readonly IMongoCollection<BsonDocument> _accounts;
    private readonly IMongoCollection<BsonDocument> _players;
    private readonly IMongoCollection<BsonDocument> _operations;
    private readonly ConnectionRegistry? _connections;
    private readonly string _backupDir;
    private readonly object _gate = new();

    public AdminBackups(MongoRuntime mongo, AdminOptions options, ConnectionRegistry? connections = null)
        : this(mongo.Database, ResolveBackupDir(options), connections)
    {
    }

    public AdminBackups(IMongoDatabase database, string backupDir, ConnectionRegistry? connections = null)
    {
        _accounts = database.GetCollection<BsonDocument>("accounts");
        _players = database.GetCollection<BsonDocument>("players");
        _operations = database.GetCollection<BsonDocument>("operations");
        _connections = connections;
        _backupDir = Path.GetFullPath(backupDir);
        Directory.CreateDirectory(_backupDir);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdRegex();

    public AdminBackupSummary[] List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_backupDir))
                return [];

            var list = new List<AdminBackupSummary>();
            foreach (var file in Directory.EnumerateFiles(_backupDir, "*.json"))
            {
                try
                {
                    var info = new FileInfo(file);
                    var doc = BsonDocument.Parse(File.ReadAllText(file, Utf8NoBom));
                    var id = doc.GetValue("id", Path.GetFileNameWithoutExtension(file)).AsString;
                    var createdStr = doc.GetValue("createdAt", "").AsString;
                    var created = DateTimeOffset.TryParse(createdStr, out var dto)
                        ? dto
                        : new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero);
                    var scope = doc.GetValue("scope", "all").AsString;
                    var accountId = doc.TryGetValue("accountId", out var accVal) && accVal.IsString
                        ? accVal.AsString
                        : null;
                    var accountCount = doc.TryGetValue("accounts", out var accArr) && accArr.IsBsonArray
                        ? accArr.AsBsonArray.Count
                        : 0;
                    var playerCount = doc.TryGetValue("players", out var plyArr) && plyArr.IsBsonArray
                        ? plyArr.AsBsonArray.Count
                        : 0;
                    list.Add(new AdminBackupSummary(id, created, scope, accountId, accountCount, playerCount, info.Length));
                }
                catch
                {
                    // Skip unreadable or corrupted backup files.
                }
            }

            return list.OrderByDescending(static b => b.CreatedAt).ToArray();
        }
    }

    public AdminBackupSummary CreateBackup(string? accountId)
    {
        var trimmed = string.IsNullOrWhiteSpace(accountId) ? null : accountId.Trim();
        var now = DateTimeOffset.Now;
        var stamp = now.ToString("yyyyMMdd-HHmmss-fff");

        List<BsonDocument> accountDocs;
        List<BsonDocument> playerDocs;
        string scope;
        string id;
        string? canonicalAccountId = null;

        if (trimmed is null)
        {
            scope = "all";
            id = $"all-{stamp}";
            accountDocs = _accounts.Find(FilterDefinition<BsonDocument>.Empty).ToList();
            playerDocs = _players.Find(FilterDefinition<BsonDocument>.Empty).ToList();
        }
        else
        {
            scope = "account";
            var account = FindAccountDocument(trimmed)
                ?? throw new ArgumentException($"Account '{trimmed}' not found.");
            canonicalAccountId = account["_id"].AsString;
            accountDocs = [account];

            var ownerKeys = CollectOwnerKeys(account);
            playerDocs = ownerKeys.Count > 0
                ? _players.Find(Builders<BsonDocument>.Filter.In("account", ownerKeys)).ToList()
                : [];

            var safeAcc = SanitizeForId(canonicalAccountId);
            id = $"acc-{safeAcc}-{stamp}";
        }

        var envelope = new BsonDocument
        {
            { "id", id },
            { "createdAt", now.ToString("O") },
            { "scope", scope },
            { "accountId", canonicalAccountId is not null ? (BsonValue)canonicalAccountId : BsonNull.Value },
            { "accounts", new BsonArray(accountDocs) },
            { "players", new BsonArray(playerDocs) }
        };

        var json = envelope.ToJson(CanonicalJson);
        var bytes = Utf8NoBom.GetBytes(json);
        var target = ResolveBackupPath(id);

        lock (_gate)
        {
            Directory.CreateDirectory(_backupDir);
            var temp = target + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
        }

        return new AdminBackupSummary(
            id,
            now,
            scope,
            canonicalAccountId,
            accountDocs.Count,
            playerDocs.Count,
            bytes.LongLength);
    }

    public AdminRestoreResult RestoreBackup(string id)
    {
        var path = ResolveBackupPath(id);
        string raw;
        lock (_gate)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"Backup '{id}' not found.");
            raw = File.ReadAllText(path, Utf8NoBom);
        }

        var envelope = BsonDocument.Parse(raw);
        var scope = envelope.GetValue("scope", "all").AsString;
        var accountsArr = envelope.TryGetValue("accounts", out var a) && a.IsBsonArray
            ? a.AsBsonArray.OfType<BsonDocument>().ToArray()
            : [];
        var playersArr = envelope.TryGetValue("players", out var p) && p.IsBsonArray
            ? p.AsBsonArray.OfType<BsonDocument>().ToArray()
            : [];

        var kicked = 0;
        if (_connections is not null)
        {
            if (scope == "all")
            {
                kicked += _connections.KickAll();
            }
            else
            {
                var kickedAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var acc in accountsArr)
                {
                    foreach (var key in CollectOwnerKeys(acc))
                    {
                        if (kickedAccounts.Add(key))
                            kicked += _connections.KickAccount(key);
                    }
                }
                foreach (var ply in playersArr)
                {
                    if (ply.TryGetValue("_id", out var idVal) && idVal.IsInt64)
                        kicked += _connections.KickRole(idVal.AsInt64);
                }
            }
        }

        var restoredAccounts = 0;
        foreach (var doc in accountsArr)
        {
            if (!doc.TryGetValue("_id", out var docId)) continue;
            _accounts.ReplaceOne(new BsonDocument("_id", docId), doc, new ReplaceOptions { IsUpsert = true });
            restoredAccounts++;
        }

        var restoredPlayers = 0;
        foreach (var doc in playersArr)
        {
            if (!doc.TryGetValue("_id", out var docId)) continue;
            _players.ReplaceOne(new BsonDocument("_id", docId), doc, new ReplaceOptions { IsUpsert = true });
            restoredPlayers++;
        }

        return new AdminRestoreResult(id, restoredAccounts, restoredPlayers, kicked);
    }

    public bool DeleteBackup(string id)
    {
        var path = ResolveBackupPath(id);
        lock (_gate)
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
    }

    public AdminResetResult ResetAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            throw new ArgumentException("Account ID is required.");

        var account = FindAccountDocument(accountId.Trim())
            ?? throw new ArgumentException($"Account '{accountId}' not found.");
        var sdkUid = account["_id"].AsString;
        var ownerKeys = CollectOwnerKeys(account);

        var players = ownerKeys.Count > 0
            ? _players.Find(Builders<BsonDocument>.Filter.In("account", ownerKeys)).ToList()
            : [];

        var kicked = 0;
        if (_connections is not null)
        {
            foreach (var key in ownerKeys)
                kicked += _connections.KickAccount(key);
            foreach (var player in players)
            {
                if (player.TryGetValue("_id", out var idVal) && idVal.IsInt64)
                    kicked += _connections.KickRole(idVal.AsInt64);
            }
        }

        var deleted = 0;
        foreach (var player in players)
        {
            if (!player.TryGetValue("_id", out var idVal)) continue;
            var res = _players.DeleteOne(new BsonDocument("_id", idVal));
            if (res.DeletedCount > 0) deleted++;
            if (idVal.IsInt64)
                _operations.DeleteMany(new BsonDocument("player", idVal.AsInt64));
        }

        return new AdminResetResult(sdkUid, deleted, kicked);
    }

    public string? FindLatestBackupIdForAccount(string accountId)
    {
        var account = FindAccountDocument(accountId.Trim());
        var sdkUid = account?["_id"].AsString ?? accountId.Trim();
        return List().FirstOrDefault(b =>
            b.Scope == "account" &&
            string.Equals(b.AccountId, sdkUid, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private BsonDocument? FindAccountDocument(string identifier)
    {
        var filters = new List<FilterDefinition<BsonDocument>>
        {
            Builders<BsonDocument>.Filter.Eq("_id", identifier),
            Builders<BsonDocument>.Filter.Eq("channelUid", identifier),
            Builders<BsonDocument>.Filter.Eq("udid", identifier),
            Builders<BsonDocument>.Filter.Eq("email", identifier.ToLowerInvariant()),
            Builders<BsonDocument>.Filter.Eq("phone", identifier)
        };
        var digits = new string(identifier.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("86", StringComparison.Ordinal) && digits.Length == 13)
            digits = digits[2..];
        if (digits.Length >= 7)
            filters.Add(Builders<BsonDocument>.Filter.Eq("phone", digits));

        return _accounts.Find(Builders<BsonDocument>.Filter.Or(filters)).FirstOrDefault();
    }

    private static List<string> CollectOwnerKeys(BsonDocument account)
    {
        var keys = new List<string>(3);
        void Add(string field)
        {
            if (account.TryGetValue(field, out var val) && val.IsString && !string.IsNullOrWhiteSpace(val.AsString))
            {
                var s = val.AsString.Trim();
                if (!keys.Contains(s, StringComparer.Ordinal))
                    keys.Add(s);
            }
        }
        Add("_id");
        Add("channelUid");
        Add("udid");
        return keys;
    }

    private string ResolveBackupPath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !ValidIdRegex().IsMatch(id) ||
            id.Contains("..", StringComparison.Ordinal) ||
            id.Contains('/') || id.Contains('\\'))
        {
            throw new ArgumentException("Invalid backup ID.");
        }

        var full = Path.GetFullPath(Path.Combine(_backupDir, id + ".json"));
        var rootWithSep = _backupDir.EndsWith(Path.DirectorySeparatorChar)
            ? _backupDir
            : _backupDir + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid backup ID.");
        return full;
    }

    private static string SanitizeForId(string value)
    {
        var sb = new StringBuilder(Math.Min(value.Length, 32));
        foreach (var ch in value)
        {
            if (sb.Length >= 32) break;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : "account";
    }

    private static string ResolveBackupDir(AdminOptions options)
    {
        var data = string.IsNullOrWhiteSpace(options.DataDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "run", "admin")
            : options.DataDirectory;
        return Path.Combine(Path.GetFullPath(data), "backups");
    }
}
