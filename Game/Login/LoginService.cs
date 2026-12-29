using System.Globalization;
using Pb.Resource;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;
using SilverPalace.Resource;

namespace SilverPalace.Game.Login;

public sealed class LoginService(IRoleStore roles, PlayerDispatcher dispatcher, WorldSessions world,
    ITableManager tables, TimeProvider clock)
{
    private readonly S_PlayerIniTable _initial = tables.Get<S_PlayerIniTable>(1);
    private readonly RoleNameRules _names = new(tables);
    private long _loginId = clock.GetUtcNow().ToUnixTimeMilliseconds();

    public LoginSession Open(ulong connectionId) => new(connectionId, world);

    public void CheckName(string name) => _names.Validate(name);

    public void InitializeName(OnlinePlayer player, string name, string second, int gender, uint language)
    {
        if (gender is not (1 or 2)) throw new RuleViolation("invalid_gender");
        // The PC snapshot defines language IDs 1..12 in DataEnumTypeConfig.LanguageTypeEnum.
        if (language is < 1 or > 12) throw new RuleViolation("invalid_language");
        CheckName(name);
        CheckName(second);
        if (name == second) throw new RuleViolation("same_name");
        roles.InitializeName(player.Id, name, second, gender);
        player.Profile = player.Profile with { Name = name, SecondName = second, Gender = gender };
    }

    public async Task<long?> LoginAccount(LoginSession session, string account)
    {
        if (session.Account != null) throw new RuleViolation("repeat_login");
        var id = await roles.FindRoleAsync(account);
        session.Account = account;
        session.RoleId = id;
        return id;
    }

    public async Task<long?> LoginAccountWithAliases(LoginSession session, string primaryAccount,
        IReadOnlyList<string?> aliases)
    {
        if (session.Account != null) throw new RuleViolation("repeat_login");
        var candidates = new List<string>(aliases.Count + 1) { primaryAccount };
        foreach (var alias in aliases)
            if (!string.IsNullOrWhiteSpace(alias))
                candidates.Add(alias.Trim());
        var summary = await roles.FindRoleSummaryAsync(candidates);
        if (summary is not null)
        {
            session.Account = summary.Account;
            session.RoleId = summary.RoleId;
            return summary.RoleId;
        }
        session.Account = primaryAccount;
        session.RoleId = null;
        return null;
    }

    public async Task<long> CreateRole(LoginSession session, string name, string secondName)
    {
        if (session.Account == null) throw new RuleViolation("no_account");
        if (session.Player != null) throw new RuleViolation("repeat_login");
        if (session.RoleId is long existing) return existing;
        if (!tables.TryGet<P_MapDataTable>(_initial.DefaultMap, out var start) || start.BClientOnly != 0)
            throw new InvalidDataException("Invalid starting map in S_PlayerIniTable.");
        var items = new Dictionary<uint, uint>();
        foreach (var entry in _initial.ItemId.ToStringUtf8().Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = entry.Split('#');
            if (pair.Length != 2 || !uint.TryParse(pair[0], CultureInfo.InvariantCulture, out var item) ||
                !uint.TryParse(pair[1], CultureInfo.InvariantCulture, out var count) || count == 0 ||
                !tables.TryGet<P_ItemTable>(item, out var row) || (row.HoldLimit != 0 && count > row.HoldLimit) ||
                !items.TryAdd(item, count))
                throw new InvalidDataException($"Invalid starting item '{entry}' in S_PlayerIniTable.");
        }
        var id = await roles.CreateRoleAsync(session.Account, name, secondName, start.ID, items);
        session.RoleId = id;
        return id;
    }

    public Task<(OnlinePlayer Player, bool FirstToday, ulong Savepoint)> LoginRole(LoginSession session, ulong roleId)
    {
        if (session.Account is not { } account) throw new RuleViolation("no_account");
        if (session.Player != null) throw new RuleViolation("repeat_login");
        if (session.RoleId is not long id || (ulong)id != roleId) throw new RuleViolation("missing_player");
        return dispatcher.Run(id, () =>
        {
            var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber;
            var (profile, savepoint) = roles.Login(account, id, day);
            var player = new OnlinePlayer(profile, world.Join(id).SessionId, (ulong)Interlocked.Increment(ref _loginId));
            session.Player = player;
            return (player, profile.LastLoginDay != day, savepoint);
        });
    }

    public Task<T> WithPlayer<T>(LoginSession session, Func<OnlinePlayer, T> operation, ulong? roleId = null)
    {
        var player = session.Player ?? throw new RuleViolation("not_logged_in");
        if (roleId.HasValue && roleId.Value != (ulong)player.Id) throw new RuleViolation("missing_player");
        return dispatcher.Run(player.Id, () =>
        {
            // Check after admission, since another connection may have taken over while we waited.
            world.Touch(player.Id, player.SessionId);
            return operation(player);
        });
    }

    public Task<bool> Logout(LoginSession session, ulong roleId) => WithPlayer(session, player =>
    {
        if (!world.Leave(player.Id, player.SessionId)) throw new RuleViolation("stale_session");
        session.Player = null;
        return true;
    }, roleId);
}
