namespace SilverPalace.Game.Player;

public sealed record RoleProfile(long Id, string Name, string SecondName, int Gender,
    ulong MapId, ulong WorldMapId, int LastLoginDay);

public sealed record PassportRoleSummary(long RoleId, string Account, string Name, string SecondName,
    int Gender, uint Level, long UpdatedAtMs);

public interface IRoleStore
{
    Task<long?> FindRoleAsync(string account);
    Task<PassportRoleSummary?> FindRoleSummaryAsync(IReadOnlyList<string> candidateAccounts);
    Task<long> CreateRoleAsync(string account, string name, string secondName, ulong mapId,
        IReadOnlyDictionary<uint, uint> inventory);
    (RoleProfile Profile, ulong Savepoint) Login(string account, long id, int day);
    void InitializeName(long id, string name, string secondName, int gender);
}
