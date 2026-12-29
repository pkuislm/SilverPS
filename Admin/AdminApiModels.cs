using System.Text.Json.Serialization;
using SilverPalace.Capture;
using SilverPalace.Game.Systems;
using SilverPalace.Http.Services;

namespace SilverPalace.Admin;

public sealed record AdminErrorResponse(string Error);
public sealed record AdminSimpleOkResponse(bool Ok, string Message);
public sealed record AdminKickResponse(bool Ok, int Kicked, string Message);
public sealed record AdminGenderResponse(bool Ok, int Gender, string Message);

public sealed record AdminSnapshotSummary(
    string Version,
    int TableCount,
    int LoadedTables,
    int MessageCount,
    int CommandCount);

public sealed record AdminMongoStatus(
    bool Ok,
    bool IsLocal,
    string Database,
    double LatencyMs,
    string? Error,
    string Message);

public sealed record AdminEndpointsInfo(string Tcp, string Dispatch, string Admin);

public sealed record AdminHotUpdateSummary(
    bool HasManifest,
    string Version,
    int PakKeyCount,
    bool ProxyEnabled,
    HotUpdateServiceStatus? Status);

public sealed record AdminOverviewResponse(
    string Version,
    string Coverage,
    DateTimeOffset StartedAt,
    long UptimeSeconds,
    int Connections,
    int Online,
    long AccountCount,
    long PlayerCount,
    long RoleCount,
    int TableCount,
    int CommandCount,
    AdminSnapshotSummary Snapshot,
    long WorkingSetBytes,
    long GcHeapBytes,
    int Threads,
    AdminMongoStatus Mongo,
    AdminEndpointsInfo Endpoints,
    AdminHotUpdateSummary HotUpdate,
    bool CaptureEnabled,
    AdminLogEntry[] RecentErrors);

public sealed record AdminOnlinePlayerItem(
    ulong ConnectionId,
    long Uid,
    string Account,
    bool Initialized,
    string Name,
    string SecondName,
    int Gender,
    ulong MapId,
    uint TeamLevel,
    uint WorldLevel,
    int CharacterCount,
    string RemoteEndPoint,
    string Address,
    bool LoggedIn,
    long ConnectedAtMs,
    long LastActiveAtMs);

public sealed record AdminPlayerCurrencyItem(uint ItemId, int MoneyType, string Name, long Count);
public sealed record AdminPlayerInventoryItem(uint ItemId, string Name, int Rarity, long Count);
public sealed record AdminPlayerCharacterItem(
    ulong InstId,
    uint CharacterId,
    string Name,
    uint Level,
    uint Exp,
    uint BreakLevel,
    int Rarity,
    bool IsMain,
    uint SkinId);
public sealed record AdminPlayerQuestItem(uint TaskType, uint TaskId, ulong Step, bool Activated);

public sealed record AdminPlayerDetailResponse(
    long Uid,
    string Account,
    string Name,
    string SecondName,
    int Gender,
    long MapId,
    long WorldMapId,
    long Revision,
    long UpdatedAtMs,
    bool Online,
    string? RemoteEndPoint,
    uint TeamLevel,
    uint TeamExp,
    uint WorldLevel,
    AdminPlayerQuestItem[] ActiveQuests,
    int FinishedQuests,
    AdminPlayerCurrencyItem[] Currencies,
    AdminPlayerInventoryItem[] Inventory,
    AdminPlayerCharacterItem[] Characters);

public sealed record AdminAccountRoleBrief(long RoleId, string Name, int Gender, uint Level, bool Online);

public sealed record AdminAccountListItem(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string Phone,
    string Email,
    string? Udid,
    string ChannelName,
    string Platform,
    string? Nickname,
    bool IsGuest,
    long BanEndTime,
    string? BanReason,
    bool Banned,
    long CreatedAtMs,
    long UpdatedAtMs,
    long? RoleId,
    string? RoleName,
    bool Online,
    AdminAccountRoleBrief? Role);

public sealed record AdminAccountsPageResponse(long Total, int Offset, int Limit, AdminAccountListItem[] Items);

public sealed record AdminAccountRoleDetail(
    long Uid,
    string Account,
    string Name,
    string SecondName,
    int Gender,
    uint TeamLevel,
    uint WorldLevel,
    int CharacterCount,
    long MapId,
    long UpdatedAtMs,
    bool Online);

public sealed record AdminAccountDetailResponse(
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string Phone,
    string Email,
    string? Udid,
    string ChannelName,
    string Platform,
    string? Nickname,
    bool IsGuest,
    long BanEndTime,
    string? BanReason,
    bool Banned,
    long CreatedAtMs,
    long UpdatedAtMs,
    AdminAccountRoleBrief? Role,
    AdminAccountRoleDetail[] Roles,
    AdminBackupSummary[] Backups);

public sealed record AdminAccountCreatedResponse(
    bool Ok,
    string SdkUid,
    long PassportId,
    string ChannelUid,
    string Phone,
    string Email,
    bool IsGuest,
    string Message);

public sealed record AdminAccountBanResponse(bool Ok, long BanEndTime, string Message);
public sealed record AdminAccountDeletedResponse(bool Ok, string SdkUid, int DeletedPlayers, string Message);

public sealed record AdminBackupActionResponse(bool Ok, AdminBackupSummary Backup, string Message);
public sealed record AdminRestoreActionResponse(bool Ok, AdminRestoreResult Result, string Message);
public sealed record AdminResetActionResponse(bool Ok, AdminResetResult Result, string Message);
public sealed record AdminDeleteBackupResponse(bool Ok, string Id, string Message);

public sealed record AdminHotUpdateManifestItem(
    string Key,
    string Version,
    int PakKeyCount,
    string Source,
    DateTimeOffset FetchedAt);

public sealed record AdminHotUpdateStatusResponse(
    bool Enabled,
    bool ProxyEnabled,
    string OfficialUrl,
    string OfficialHotUpdateUrl,
    int CacheTtlSeconds,
    string CacheDirectory,
    bool HasHeiToken,
    bool HasChannelToken,
    bool HasUpstreamAuth,
    string? SeedVersion,
    AdminHotUpdateManifestItem[] Manifests,
    HotUpdateCacheEntryDto[] Entries);

public sealed record AdminHotUpdateActionResponse(bool Ok, HotUpdateServiceStatus Status, string Message);

public sealed record AdminCaptureRecordsResponse(
    bool Enabled,
    IReadOnlyList<CaptureRouteInfo> Routes,
    IReadOnlyList<CaptureSummary> Records);

public sealed record AdminCaptureSingleRecordResponse(bool Enabled, CaptureRecord Record);
public sealed record AdminCaptureSendResponse(bool Ok, string CaptureId, int StatusCode, string ContentType, string Body);
public sealed record AdminCaptureClearResponse(bool Ok, bool Cleared, string Message);

public sealed record AdminCommandExecResponse(bool Ok, string Output, string Message);

public sealed record AdminItemView(
    uint Id,
    string Name,
    string Desc,
    int Rarity,
    int Rare,
    uint HoldLimit,
    uint ItemType,
    uint ShowType,
    int UseType);

public sealed record AdminCharacterView(
    uint Id,
    uint CharacterId,
    string Name,
    string Title,
    int Rarity,
    int RareType,
    int ElementType,
    int GenderType);

public sealed record AdminConfigEntry(string Group, string Key, string Value);

public sealed record AdminRuntimeSettingsDto(
    bool Packets,
    bool PacketWarnings,
    bool PacketBodies,
    bool PacketPing,
    bool HttpRequests,
    bool AutoCreateAccount,
    bool HotUpdateProxyEnabled,
    int HotUpdateCacheTtlSeconds);

public sealed record AdminSettingsResponse(
    AdminRuntimeSettingsDto Runtime,
    string ConfigPath,
    AdminConfigEntry[] Entries,
    AdminConfigEntry[] Startup);

public sealed record AdminSettingsSaveResponse(bool Ok, bool Persisted, string Message);

public sealed record AdminActivitySaveResponse(
    long Revision,
    uint Now,
    IReadOnlyList<ActivityScheduleRow> Activities,
    int Pushed);

public sealed record AdminGachaSaveResponse(
    long Revision,
    uint Now,
    IReadOnlyList<GachaScheduleRow> Pools,
    int Pushed);

public sealed record AdminReplayFileItem(string Path, string Name, long SizeBytes, DateTime ModifiedAt);
public sealed record AdminReplayFilesResponse(AdminReplayFileItem[] Files, bool HasReport);

public sealed record AdminReplayDiffItem(
    int TxIndex,
    uint RequestCmdId,
    string RequestCmdName,
    string Verdict,
    uint? ExpectedReplyCmdId,
    uint? ActualReplyCmdId,
    int? ExpectedResultCode,
    int? ActualResultCode,
    string Summary,
    string ExpectedJson,
    string ActualJson);

public sealed record AdminReplayRunResponse(
    string CaptureName,
    int TotalTransactions,
    int PassCount,
    int WarnCount,
    int MissingCount,
    int FailCount,
    double ElapsedMs,
    SilverPalace.Diagnostics.Replay.ReplaySeedSummary Seed,
    IReadOnlyList<SilverPalace.Diagnostics.Replay.ReplayCommandStat> CommandStats,
    AdminReplayDiffItem[] Diffs,
    bool HasReport);
