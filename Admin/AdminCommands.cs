using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Database;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Player;
using SilverPalace.Http.Services;
using SilverPalace.Network;
using SilverPalace.Resource;

namespace SilverPalace.Admin;

public sealed record CommandDescriptor(string Name, string Usage, string Description);

public sealed class AdminCommands
{
    private const int AddHeadIconUseType = 24;

    public static readonly CommandDescriptor[] Descriptors =
    [
        new("help", "help", "显示所有可用管理命令"),
        new("online", "online", "查看当前在线玩家连接列表"),
        new("give", "give <uid> <itemId> <count>", "发放或扣除玩家道具（支持在线与离线）"),
        new("level", "level <uid> <teamLevel> [worldLevel]", "设置玩家团队等级与可选世界等级"),
        new("unlockchar", "unlockchar <uid> <characterId>", "为玩家解锁指定角色"),
        new("gender", "gender <uid> <male|female>", "切换主角性别（同步 MongoDB 与在线会话）"),
        new("kick", "kick <uid|all>", "踢出指定玩家或全部在线玩家"),
        new("ban", "ban <sdkUid|uid> <minutes|perm> [reason]", "封禁账号（可填 UID 或账号 ID）并踢下线"),
        new("unban", "unban <sdkUid|uid>", "解封账号"),
        new("hotupdate", "hotupdate refresh", "立即刷新热更清单缓存")
    ];

    private readonly IMongoCollection<BsonDocument> _players;
    private readonly IGameplayStore _gameplayStore;
    private readonly IAccountStore _accounts;
    private readonly ITableManager _tables;
    private readonly PlayerDispatcher _dispatcher;
    private readonly AdminCatalog _catalog;
    private readonly AdminAudit _audit;
    private readonly IServiceProvider _services;
    private readonly ConnectionRegistry? _connections;

    public AdminCommands(
        MongoRuntime mongo,
        IGameplayStore gameplayStore,
        IAccountStore accounts,
        ITableManager tables,
        PlayerDispatcher dispatcher,
        AdminCatalog catalog,
        AdminAudit audit,
        IServiceProvider services,
        ConnectionRegistry? connections = null)
    {
        _players = mongo.Database.GetCollection<BsonDocument>("players");
        _gameplayStore = gameplayStore;
        _accounts = accounts;
        _tables = tables;
        _dispatcher = dispatcher;
        _catalog = catalog;
        _audit = audit;
        _services = services;
        _connections = connections;
    }

    public async Task<(bool Ok, string Output)> ExecuteAsync(string line, string source = "console")
    {
        if (string.IsNullOrWhiteSpace(line))
            return (false, "请输入命令，输入 help 查看帮助。");

        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return (false, "请输入命令，输入 help 查看帮助。");

        var cmd = parts[0].ToLowerInvariant();
        try
        {
            return cmd switch
            {
                "help" or "?" => (true, FormatHelp()),
                "online" => (true, FormatOnline()),
                "give" => await HandleGiveAsync(parts, source),
                "level" => await HandleLevelAsync(parts, source),
                "unlockchar" => await HandleUnlockCharAsync(parts, source),
                "gender" => await HandleGenderAsync(parts, source),
                "kick" => HandleKick(parts, source),
                "ban" => await HandleBanAsync(parts, source),
                "unban" => await HandleUnbanAsync(parts, source),
                "hotupdate" => HandleHotUpdate(parts, source),
                _ => (false, $"未知命令: {cmd}，输入 help 查看可用命令。")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            return (false, ex.Message);
        }
    }

    private static string FormatHelp()
    {
        var sb = new StringBuilder();
        sb.AppendLine("可用命令：");
        foreach (var d in Descriptors)
            sb.AppendLine($"  {d.Usage,-40} {d.Description}");
        return sb.ToString().TrimEnd();
    }

    private string FormatOnline()
    {
        if (_connections is null)
            return "ConnectionRegistry 未启用。";
        var conns = _connections.Snapshot();
        if (conns.Length == 0)
            return "当前没有在线连接。";

        var sb = new StringBuilder();
        sb.AppendLine($"在线连接数: {conns.Length}");
        foreach (var c in conns)
        {
            var p = c.Session.Player;
            var uid = p?.Id ?? c.Session.RoleId ?? 0;
            var name = p is not null ? p.Profile.Name : "未入世界";
            var account = c.Session.Account ?? "—";
            sb.AppendLine($"  conn={c.ConnectionId} uid={uid} name={name} account={account} remote={c.RemoteEndPoint}");
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<(bool Ok, string Output)> HandleGiveAsync(string[] parts, string source)
    {
        if (parts.Length < 4 ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var itemId) || itemId == 0 ||
            !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count == 0)
        {
            return (false, "用法: give <uid> <itemId> <count>");
        }
        var output = await GiveAsync(uid, itemId, count, source);
        return (true, output);
    }

    private async Task<(bool Ok, string Output)> HandleLevelAsync(string[] parts, string source)
    {
        if (parts.Length < 3 ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var teamLevel) || teamLevel == 0)
        {
            return (false, "用法: level <uid> <teamLevel> [worldLevel]");
        }
        uint? worldLevel = null;
        if (parts.Length >= 4)
        {
            if (!uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var wl) || wl == 0)
                return (false, "worldLevel 必须为正整数。");
            worldLevel = wl;
        }
        var output = await SetLevelAsync(uid, teamLevel, worldLevel, source);
        return (true, output);
    }

    private async Task<(bool Ok, string Output)> HandleUnlockCharAsync(string[] parts, string source)
    {
        if (parts.Length < 3 ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid <= 0 ||
            !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var charId) || charId == 0)
        {
            return (false, "用法: unlockchar <uid> <characterId>");
        }
        var output = await UnlockCharacterAsync(uid, charId, source);
        return (true, output);
    }

    private async Task<(bool Ok, string Output)> HandleGenderAsync(string[] parts, string source)
    {
        if (parts.Length < 3 ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid <= 0)
        {
            return (false, "用法: gender <uid> <male|female>");
        }
        var gender = ParseGender(parts[2]);
        if (gender == 0)
            return (false, "性别参数无效，请使用 male/female 或 1/2。");
        var output = await SetGenderAsync(uid, gender, source);
        return (true, output);
    }

    private (bool Ok, string Output) HandleKick(string[] parts, string source)
    {
        if (parts.Length < 2)
            return (false, "用法: kick <uid|all>");
        if (parts[1].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var count = KickAll(source);
            return (true, $"已断开 {count} 个连接。");
        }
        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid <= 0)
            return (false, "用法: kick <uid|all>");
        var kicked = KickRole(uid, source);
        return (true, kicked > 0 ? $"已踢出 UID {uid}（{kicked} 个连接）。" : $"UID {uid} 当前不在线。");
    }

    private async Task<(bool Ok, string Output)> HandleBanAsync(string[] parts, string source)
    {
        if (parts.Length < 3)
            return (false, "用法: ban <sdkUid|uid> <minutes|perm> [reason]");
        var target = parts[1];
        var durationToken = parts[2].ToLowerInvariant();
        long banEndTime;
        if (durationToken is "perm" or "permanent" or "-1")
        {
            banEndTime = -1;
        }
        else if (long.TryParse(durationToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
        {
            banEndTime = DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeSeconds();
        }
        else
        {
            return (false, "封禁时长无效，请填写正整数分钟数或 perm。");
        }
        var reason = parts.Length > 3 ? string.Join(' ', parts.Skip(3)) : null;
        var output = await BanAsync(target, banEndTime, reason, source);
        return (true, output);
    }

    private async Task<(bool Ok, string Output)> HandleUnbanAsync(string[] parts, string source)
    {
        if (parts.Length < 2)
            return (false, "用法: unban <sdkUid|uid>");
        var output = await UnbanAsync(parts[1], source);
        return (true, output);
    }

    private (bool Ok, string Output) HandleHotUpdate(string[] parts, string source)
    {
        if (parts.Length < 2 || !parts[1].Equals("refresh", StringComparison.OrdinalIgnoreCase))
            return (false, "用法: hotupdate refresh");
        var ok = RefreshHotUpdate(source);
        return ok
            ? (true, "已刷新热更清单缓存。")
            : (false, "HotUpdateManifestService 未启用。");
    }

    public async Task<string> GiveAsync(long uid, uint itemId, long count, string source = "admin")
    {
        if (uid <= 0) throw new ArgumentException("UID 必须为正整数。");
        if (itemId == 0 || count == 0) throw new ArgumentException("道具 ID 与数量不能为 0。");
        if (!_tables.TryGet<P_ItemTable>(itemId, out var itemRow))
            throw new ArgumentException($"P_ItemTable 中不存在道具 {itemId}。");

        var itemName = _catalog.GetItemName(itemId);
        var online = _connections?.FindByRole(uid) is not null;

        var newBalance = await _dispatcher.Run(uid, () =>
        {
            var filter = new BsonDocument("_id", uid);
            var doc = _players.Find(filter).FirstOrDefault()
                ?? throw new ArgumentException($"玩家 UID {uid} 不存在。");

            var revision = doc.GetValue("revision", 0L).ToInt64();
            var inv = doc.TryGetValue("inventory", out var invVal) && invVal.IsBsonDocument
                ? invVal.AsBsonDocument
                : new BsonDocument();
            var key = itemId.ToString(CultureInfo.InvariantCulture);
            var current = inv.TryGetValue(key, out var val) ? val.ToInt64() : 0L;
            var updated = checked(current + count);
            if (updated < 0)
                throw new InvalidOperationException($"道具数量不足（当前 {current}，扣除 {-count}）。");

            var limit = itemRow.HoldLimit == 0 ? uint.MaxValue : itemRow.HoldLimit;
            if (updated > limit)
                throw new InvalidOperationException($"超过道具持有上限 {limit}（当前 {current}，目标 {updated}）。");

            var match = new BsonDocument { { "_id", uid }, { "revision", revision } };
            var field = "inventory." + key;
            var update = Builders<BsonDocument>.Update
                .Set("revision", checked(revision + 1))
                .Set("updatedAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            update = updated == 0 ? update.Unset(field) : update.Set(field, updated);

            if (_players.UpdateOne(match, update).MatchedCount != 1)
                throw new InvalidOperationException("玩家数据发生并发修改，请重试。");

            return updated;
        });

        var sign = count > 0 ? $"+{count}" : count.ToString(CultureInfo.InvariantCulture);
        var msg = $"已更新 UID {uid} 道具 {itemName}({itemId}) {sign}，当前数量 {newBalance}" +
                  (online ? "（在线玩家需重登或下次同步后可见）" : "（离线入库）");
        _audit.Record($"give:{source}", $"UID {uid}", $"{itemName}({itemId}) {sign} -> {newBalance}");
        return msg;
    }

    public async Task<string> SetLevelAsync(long uid, uint teamLevel, uint? worldLevel, string source = "admin")
    {
        if (uid <= 0) throw new ArgumentException("UID 必须为正整数。");
        if (!_tables.TryGet<P_TeamLevelTable>(teamLevel, out _))
        {
            if (_tables.TryGet(TableNames.TeamLevels, out var tTable) && tTable.Row(teamLevel) is null)
                throw new ArgumentException($"P_TeamLevelTable 中不存在团队等级 {teamLevel}。");
        }
        if (worldLevel.HasValue && !_tables.TryGet<P_WorldLevelTable>(worldLevel.Value, out _))
        {
            if (_tables.TryGet(TableNames.WorldLevels, out var wTable) && wTable.Row(worldLevel.Value) is null)
                throw new ArgumentException($"P_WorldLevelTable 中不存在世界等级 {worldLevel.Value}。");
        }

        var online = _connections?.FindByRole(uid) is not null;
        var applied = await _dispatcher.Run(uid, () =>
        {
            var doc = _players.Find(new BsonDocument("_id", uid)).FirstOrDefault()
                ?? throw new ArgumentException($"玩家 UID {uid} 不存在。");
            var gender = doc.GetValue("gender", 0).ToInt32();
            var (view, state) = _gameplayStore.LoadGameplay(uid);
            state ??= InitializeGameplayState(gender);
            state.TeamLevel = teamLevel;
            if (worldLevel.HasValue)
                state.WorldLevel = worldLevel.Value;
            _gameplayStore.SaveGameplay(view, state, new Dictionary<uint, long>(), null);
            return (state.TeamLevel, state.WorldLevel);
        });

        var msg = $"已设置 UID {uid} 团队等级={applied.TeamLevel}，世界等级={applied.WorldLevel}" +
                  (online ? "（在线玩家需重登后可见）" : "");
        _audit.Record($"level:{source}", $"UID {uid}", $"team={applied.TeamLevel}, world={applied.WorldLevel}");
        return msg;
    }

    public async Task<string> UnlockCharacterAsync(long uid, uint charId, string source = "admin")
    {
        if (uid <= 0) throw new ArgumentException("UID 必须为正整数。");
        if (!_tables.TryGet<P_CharacterTable>(charId, out var charRow))
            throw new ArgumentException($"P_CharacterTable 中不存在角色 {charId}。");

        var charName = _catalog.GetCharacterName(charId);
        var online = _connections?.FindByRole(uid) is not null;

        var added = await _dispatcher.Run(uid, () =>
        {
            var doc = _players.Find(new BsonDocument("_id", uid)).FirstOrDefault()
                ?? throw new ArgumentException($"玩家 UID {uid} 不存在。");
            var gender = doc.GetValue("gender", 0).ToInt32();
            var (view, state) = _gameplayStore.LoadGameplay(uid);
            state ??= InitializeGameplayState(gender);

            if (state.Characters.Owned.Values.Any(c => c.CharacterId == charId))
                return false;

            var instId = checked(state.Characters.Owned.Keys.DefaultIfEmpty().Max() + 1);
            state.Characters.Owned.Add(instId, new OwnedCharacter
            {
                InstId = instId,
                CharacterId = charId,
                Level = 1
            });
            if (state.Characters.MainInstanceId == 0)
                state.Characters.MainInstanceId = instId;

            foreach (var gainItem in charRow.UnlockGainItems)
            {
                if (_tables.TryGet<P_ItemTable>(gainItem, out var item) &&
                    item.UseType == AddHeadIconUseType &&
                    item.Param.Count == 1 &&
                    _tables.TryGet<P_HeadIconTable>(item.Param[0], out _))
                {
                    state.Characters.UnlockedHeadIcons.Add(checked((int)item.Param[0]));
                }
            }

            _gameplayStore.SaveGameplay(view, state, new Dictionary<uint, long>(), null);
            return true;
        });

        var msg = added
            ? $"已为 UID {uid} 解锁角色 {charName}({charId})" + (online ? "（在线玩家需重登后可见）" : "")
            : $"UID {uid} 已拥有角色 {charName}({charId})，未重复添加。";
        _audit.Record($"unlockchar:{source}", $"UID {uid}", $"{charName}({charId}) added={added}");
        return msg;
    }

    public async Task<string> SetGenderAsync(long uid, int gender, string source = "admin")
    {
        if (uid <= 0) throw new ArgumentException("UID 必须为正整数。");
        if (gender is not ((int)EnmGender.Male or (int)EnmGender.Female))
            throw new ArgumentException("性别值必须为 1(male) 或 2(female)。");

        var genderLabel = gender == (int)EnmGender.Male ? "男(1)" : "女(2)";
        var charService = _services.GetService<CharacterService>();
        var onlineConn = _connections?.FindByRole(uid);

        await _dispatcher.Run(uid, () =>
        {
            var doc = _players.Find(new BsonDocument("_id", uid)).FirstOrDefault()
                ?? throw new ArgumentException($"玩家 UID {uid} 不存在。");

            var (view, state) = _gameplayStore.LoadGameplay(uid);
            state ??= InitializeGameplayState(gender);
            if (charService is not null)
                charService.SyncProtagonistGender(state, gender);

            _gameplayStore.SaveGameplay(view, state, new Dictionary<uint, long>(), null);

            _players.UpdateOne(
                new BsonDocument("_id", uid),
                Builders<BsonDocument>.Update
                    .Set("gender", gender)
                    .Set("updatedAtMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

            if (onlineConn?.Session.Player is { } player && player.Id == uid)
                player.Profile = player.Profile with { Gender = gender };

            return true;
        });

        var msg = $"已将 UID {uid} 主角性别更新为 {genderLabel}" +
                  (onlineConn is not null ? "（已同步在线 Profile，建议重登以刷新客户端模型）" : "");
        _audit.Record($"gender:{source}", $"UID {uid}", genderLabel);
        return msg;
    }

    public int KickRole(long uid, string source = "admin")
    {
        if (_connections is null)
            throw new InvalidOperationException("ConnectionRegistry 未启用。");
        var kicked = _connections.KickRole(uid);
        _audit.Record($"kick:{source}", $"UID {uid}", $"kicked={kicked}");
        return kicked;
    }

    public int KickAll(string source = "admin")
    {
        if (_connections is null)
            throw new InvalidOperationException("ConnectionRegistry 未启用。");
        var kicked = _connections.KickAll();
        _audit.Record($"kick-all:{source}", "server", $"kicked={kicked}");
        return kicked;
    }

    public async Task<string> BanAsync(string identifier, long banEndTime, string? reason, string source = "admin")
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("缺少账号或 UID。");

        var account = await ResolveAccountAsync(identifier.Trim())
            ?? throw new ArgumentException($"未找到账号或角色: {identifier}");
        var updated = await _accounts.SetBanAsync(account.SdkUid, banEndTime, reason)
            ?? throw new ArgumentException($"账号 {account.SdkUid} 更新失败。");

        var kicked = 0;
        if (_connections is not null && updated.IsBanned(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            kicked += _connections.KickAccount(updated.SdkUid);
            kicked += _connections.KickAccount(updated.ChannelUid);
            if (!string.IsNullOrWhiteSpace(updated.Udid))
                kicked += _connections.KickAccount(updated.Udid);
        }

        var desc = banEndTime == -1
            ? "永久封禁"
            : $"封禁至 {DateTimeOffset.FromUnixTimeSeconds(banEndTime).ToLocalTime():yyyy-MM-dd HH:mm:ss}";
        if (!string.IsNullOrWhiteSpace(reason))
            desc += $" ({reason.Trim()})";
        _audit.Record($"ban:{source}", updated.SdkUid, $"{desc}, kicked={kicked}");
        return $"已{desc}账号 {updated.SdkUid}，断开连接 {kicked} 个。";
    }

    public async Task<string> UnbanAsync(string identifier, string source = "admin")
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("缺少账号或 UID。");

        var account = await ResolveAccountAsync(identifier.Trim())
            ?? throw new ArgumentException($"未找到账号或角色: {identifier}");
        await _accounts.SetBanAsync(account.SdkUid, 0, null);
        _audit.Record($"unban:{source}", account.SdkUid, "已解封");
        return $"已解封账号 {account.SdkUid}。";
    }

    public bool RefreshHotUpdate(string source = "admin")
    {
        var svc = _services.GetService<HotUpdateManifestService>();
        if (svc is null) return false;
        svc.InvalidateFreshness();
        _audit.Record($"hotupdate-refresh:{source}", "hotupdate", "缓存已失效，将在下次请求刷新");
        return true;
    }

    public static int ParseGender(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        return value.Trim().ToLowerInvariant() switch
        {
            "male" or "m" or "1" or "男" or "男侦探" => (int)EnmGender.Male,
            "female" or "f" or "2" or "女" or "女侦探" => (int)EnmGender.Female,
            _ => 0
        };
    }

    private async Task<AccountRecord?> ResolveAccountAsync(string identifier)
    {
        var direct = await _accounts.FindByIdentifierAsync(identifier);
        if (direct is not null) return direct;

        if (long.TryParse(identifier, NumberStyles.Integer, CultureInfo.InvariantCulture, out var roleId) && roleId > 0)
        {
            var playerDoc = await _players.Find(new BsonDocument("_id", roleId)).FirstOrDefaultAsync();
            if (playerDoc is not null && playerDoc.TryGetValue("account", out var accVal) && accVal.IsString)
                return await _accounts.FindByIdentifierAsync(accVal.AsString);
        }
        return null;
    }

    private GameplayState InitializeGameplayState(int gender)
    {
        var state = new GameplayState();
        var charService = _services.GetService<CharacterService>();
        var teamService = _services.GetService<SilverPalace.Game.Teams.TeamService>();
        var questService = _services.GetService<SilverPalace.Game.Quests.QuestService>();
        charService?.Initialize(state, gender);
        teamService?.Initialize(state);
        questService?.Initialize(state);
        return state;
    }
}
