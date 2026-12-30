using Google.Protobuf;
using Pb.Network;
using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Resource;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Game.Player;

public sealed record SavedInteractState(uint Type, uint State);
public sealed record SavedCustomSetting(string Value, uint Version);
public sealed record SavedMailItem(uint ItemId, uint Count);

public sealed class SavedMail
{
    public uint MailId { get; set; }
    public bool Important { get; set; }
    public bool Open { get; set; }
    public bool HasRcvAttach { get; set; }
    public uint Time { get; set; }
    public uint ExpireTime { get; set; }
    public uint Type { get; set; } = 1;
    public uint TemplateId { get; set; }
    public string Language { get; set; } = "zh_CN";
    public string Title { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Content { get; set; } = "";
    public List<SavedMailItem> Items { get; set; } = [];
}

public sealed class SavedAbyssRoom
{
    public uint RoomId { get; set; }
    public ulong FinishTime { get; set; }
}

public sealed class SavedAbyssLayer
{
    public uint Layer { get; set; }
    public uint Star { get; set; }
    public bool IsPassed { get; set; }
    public List<SavedAbyssRoom> Rooms { get; set; } = [];
}

public sealed class SavedAbyssRecord
{
    public uint AbyssId { get; set; }
    public uint StarAwarded { get; set; }
    public List<SavedAbyssLayer> Layers { get; set; } = [];
}

public sealed class SavedGachaPoolState
{
    public uint AccumulateDrawCount { get; set; }
    public bool SelfSelectClaimed { get; set; }
    public HashSet<uint> ClaimedRebates { get; set; } = [];
    public uint DailyDrawsUsed { get; set; }
    public int DailyDrawDay { get; set; }
}

public sealed class SavedGachaTypePity
{
    public uint SsrPity { get; set; }
    public uint SrPity { get; set; }
    public uint SrUpPity { get; set; }
    public bool GuaranteedUp { get; set; }
}

public sealed class GachaState
{
    public bool FirstMultiDone { get; set; }
    public Dictionary<uint, SavedGachaPoolState> Pools { get; set; } = [];
    public Dictionary<uint, SavedGachaTypePity> TypePity { get; set; } = [];
    public Dictionary<uint, uint> CharacterObtainCounts { get; set; } = [];
}

public sealed class SavedUrbanMemory
{
    public uint Level { get; set; }
    public uint Exp { get; set; }
}

public sealed class SavedAffinityInfo
{
    public uint Level { get; set; } = 1;
    public uint Exp { get; set; }
    public uint AssistantPos { get; set; }
    public uint RemainingDayGiftCnt { get; set; } = 3;
    public uint RemainingExtraDayGiftCnt { get; set; }
    public uint ClaimedRewardLevel { get; set; }
    public uint TotalCompanionDays { get; set; } = 1;
    public uint TotalGiftCount { get; set; }
    public uint ReadStage { get; set; }
    public HashSet<uint> ReadIntelIds { get; set; } = [];
    public HashSet<uint> ReadVoiceIds { get; set; } = [];
    public HashSet<uint> CompletedCoupleActionIds { get; set; } = [];
    public HashSet<uint> UnlockedMemoirPhotos { get; set; } = [];
    public HashSet<uint> ReadMemoirPhotoIds { get; set; } = [];
    public HashSet<uint> ReadMemoirEventIds { get; set; } = [];
    public HashSet<uint> CompletedDateTaskIds { get; set; } = [];
    public Dictionary<uint, uint> InviteLocationCounts { get; set; } = [];
    public Dictionary<uint, List<uint>> InviteScenarioIds { get; set; } = [];
    public uint CoverPhotoId { get; set; }
}

public sealed class SavedMemoirEvent
{
    public ulong CharUid { get; set; }
    public uint Id { get; set; }
    public uint EventType { get; set; }
    public uint Param { get; set; }
    public uint CreateTs { get; set; }
    public uint CompanionDays { get; set; } = 1;
    public bool IsFavorite { get; set; }
    public bool IsRead { get; set; }
}

public sealed class SavedLetter
{
    public uint Id { get; set; }
    public int State { get; set; } = (int)EnmLetterState.Unread;
    public uint RecvTime { get; set; }
    public uint ReadTime { get; set; }
    public uint ReplyTime { get; set; }
    public uint OptionId { get; set; }
    public bool IsRewarded { get; set; }
    public List<SavedMailItem> CommitItems { get; set; } = [];
}

public sealed class SavedBigMonthCardState
{
    public int Grade { get; set; }
    public uint Level { get; set; }
    public uint Exp { get; set; }
    public uint TotalDailyExp { get; set; }
    public uint TotalWeeklyExp { get; set; }
    public HashSet<uint> ClaimedEventIds { get; set; } = [];
    public HashSet<uint> ClaimedFreeLevels { get; set; } = [];
    public HashSet<uint> ClaimedPaidLevels { get; set; } = [];
}

public sealed class SavedBlindboxRecord
{
    public uint DropId { get; set; }
    public ulong DrawTime { get; set; }
}

public sealed class SavedDynamicCollection
{
    public ulong UniqId { get; set; }
    public uint CfgId { get; set; }
    public int Status { get; set; }
    public ulong BlockId { get; set; }
    public int FromType { get; set; }
    public ulong FromId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
}

public sealed class SavedDungeonRewardSelection
{
    public uint SelectDropId { get; set; }
    public uint ContinuousTimes { get; set; } = 1;
}

public sealed class SavedHouseInfo
{
    public uint HouseId { get; set; }
    public int State { get; set; } = 1; // EnmHouseState: 1=Unlock/Purchasable, 2=Owned
    public bool Owned { get; set; }
    public uint Level { get; set; } = 1;
    public uint Income { get; set; }
    public uint IntelPendingIncome { get; set; }
    public List<ulong> DispatchedChars { get; set; } = [];
    public long DispatchTime { get; set; }
    public long LastSettleTime { get; set; }
    public List<ulong> InteriorResidents { get; set; } = [];
}

public sealed class SavedHouseSysState
{
    public uint Level { get; set; } = 1;
    public ulong Exp { get; set; }
    public uint CurTargetGroup { get; set; } = 1;
    public ulong AccIncome { get; set; }
    public long LastClaimTime { get; set; }
}

public sealed class SavedFurniturePlacement
{
    public uint SlotId { get; set; }
    public uint ItemId { get; set; }
}

public sealed class SavedEquipment
{
    public ulong Uid { get; set; }
    public uint Tid { get; set; }
    public ulong OwnerCharUid { get; set; }
    public bool IsLock { get; set; }
    public List<uint> RefineLevels { get; set; } = [];
    public uint EnchantAttrId { get; set; }
    public uint EnchantLevel { get; set; }
    public uint PendingEnchantAttrId { get; set; }
    public uint PendingEnchantLevel { get; set; }
}

public sealed class SavedVehicle
{
    public ulong Uid { get; set; }
    public int Id { get; set; }
    public HashSet<int> SkinIds { get; set; } = [];
}

public sealed class SavedMapTrackTarget
{
    public ulong MapId { get; set; }
    public uint TagType { get; set; }
    public ulong TagId { get; set; }
}

public sealed class SavedWantedState
{
    public uint CreditExp { get; set; }
    public uint CreditLevel { get; set; } = 1;
    public HashSet<uint> ClaimedCreditLevels { get; set; } = [];
    public HashSet<uint> ActiveTalents { get; set; } = [];
    public uint TalentPoints { get; set; }
    public uint ActiveEntryId { get; set; }
    public uint Step { get; set; }
    public uint Stamina { get; set; } = 100;
    public Dictionary<uint, uint> ChooseDrops { get; set; } = [];
    public Dictionary<uint, uint> Switches { get; set; } = [];
    public List<uint> Blessings { get; set; } = [];
    public List<uint> Relics { get; set; } = [];
    public List<uint> Bionics { get; set; } = [];
    public HashSet<uint> OwnedGems { get; set; } = [];
    public HashSet<uint> PassedIds { get; set; } = [];
    public ulong FinishCount { get; set; }
}

public sealed class SavedBalatroState
{
    public bool InRun { get; set; }
    public uint LevelId { get; set; }
    public uint Gold { get; set; }
    public uint BlindIndex { get; set; }
    public string SnapshotJson { get; set; } = "";
    public HashSet<uint> ClearedLevels { get; set; } = [];
    public ulong PassCount { get; set; }
}

public sealed class SavedHorseRaceState
{
    public HashSet<uint> UnlockedTracks { get; set; } = [];
    public Dictionary<uint, uint> BestScores { get; set; } = [];
    public HashSet<uint> ClaimedReplayTracks { get; set; } = [];
    public uint ActiveTrackId { get; set; }
    public ulong FinishCount { get; set; }
}

public sealed class SavedCoffeeState
{
    public Dictionary<uint, uint> StageScores { get; set; } = [];
    public HashSet<uint> ClaimedStageRewards { get; set; } = [];
    public uint ActiveStageId { get; set; }
    public ulong FinishCount { get; set; }
}

public sealed class SavedHuntState
{
    public HashSet<uint> UnlockedStages { get; set; } = [1];
    public HashSet<uint> AcceptedEntries { get; set; } = [];
    public HashSet<uint> CompletedEntries { get; set; } = [];
    public ulong FinishCount { get; set; }
}

public sealed class SavedSilverCreatureState
{
    public uint InstituteLevel { get; set; } = 1;
    public List<uint> OwnedIds { get; set; } = [];
}

public sealed class SavedProfileCosmetics
{
    public uint HeadIconId { get; set; }
    public uint HeadFrameId { get; set; } = 22220001;
    public uint TitleId { get; set; }
    public uint DecorationId { get; set; }
    public string Introduction { get; set; } = "";
    public List<ulong> DisplayCharUids { get; set; } = [];
}

public sealed class SavedChatMessage
{
    public ulong SenderUid { get; set; }
    public string Content { get; set; } = "";
    public uint Timestamp { get; set; }
}

public sealed class GameplayState
{
    public QuestState Quests { get; set; } = new();
    public CharacterState Characters { get; set; } = new();
    public MotiveState Motives { get; set; } = new();
    public TeamState Teams { get; set; } = new();
    public Dictionary<uint, MealBuff> MealBuffs { get; set; } = [];
    public uint TeamLevel { get; set; } = 1;
    public uint TeamExp { get; set; }
    public HashSet<uint> ClaimedLevels { get; set; } = [];
    public uint WorldLevel { get; set; } = 1;
    public uint? Satiety { get; set; }
    public uint? Stamina { get; set; }
    public long StaminaFullTime { get; set; }
    public ReturnPoint? ReturnPoint { get; set; }
    public ReturnPoint? LastWorldLocation { get; set; }
    public ulong CurrentSavepoint { get; set; }
    public HashSet<ulong> UnlockedSavepoints { get; set; } = [];
    public uint GameMinutes { get; set; }
    public uint Weather { get; set; }
    public QuestKey? TimeLock { get; set; }
    public Dictionary<uint, uint> SettingModules { get; set; } = [];
    public Dictionary<uint, Dictionary<uint, string>> SettingValues { get; set; } = [];
    public Dictionary<uint, SavedCustomSetting> CustomSettings { get; set; } = [];
    public uint SettingVersion { get; set; } = 1;
    public HashSet<uint> StartedRookieGuides { get; set; } = [];
    public HashSet<uint> CompletedRookieGuides { get; set; } = [1001];
    public Dictionary<uint, List<uint>> RookieGuideEvents { get; set; } = new() { [1001] = [1] };
    public HashSet<uint> ReadGuides { get; set; } = [];
    public Dictionary<ulong, SavedInteractState> InteractStates { get; set; } = [];
    public HashSet<uint> PlayedUnlockAnimations { get; set; } = [];
    public HashSet<uint> UnlockedFeatures { get; set; } = [];
    public HashSet<ulong> UnlockedTeleports { get; set; } = [];
    public HashSet<ulong> UnlockedSubRegions { get; set; } = [];
    public Dictionary<ulong, HashSet<uint>> ClaimedRegionRewards { get; set; } = [];
    public HashSet<string> TriggeredProgressEvents { get; set; } = [];
    public Dictionary<ulong, int> CollectedWorldObjects { get; set; } = [];
    public HashSet<ulong> UnlockedWorldObjects { get; set; } = [];
    public HashSet<uint> UnlockedLockInstances { get; set; } = [];
    public ulong NextDynamicCollectionId { get; set; } = 1_000_000_000;
    public Dictionary<ulong, SavedDynamicCollection> DynamicCollections { get; set; } = [];
    public List<SavedMail> Mails { get; set; } = [];
    public HashSet<uint> SeededStarterMailIds { get; set; } = [];
    public uint NextMailId { get; set; } = 1000;
    public uint SignInTotalDays { get; set; } = 1;
    public int LastSignInDayNumber { get; set; }
    public HashSet<uint> UnlockedActivities { get; set; } = [];
    public Dictionary<uint, HashSet<uint>> ClaimedSignInDays { get; set; } = [];
    public HashSet<uint> ClaimedActivityTasks { get; set; } = [];
    public Dictionary<uint, HashSet<uint>> ClaimedSignGiftDays { get; set; } = [];
    public List<SavedAbyssRecord> AbyssRecords { get; set; } = [];
    public uint CurAbyssId { get; set; }
    public uint CurAbyssLayer { get; set; }
    public uint CurAbyssRoom { get; set; }
    public GachaState Gacha { get; set; } = new();
    public HashSet<uint> PlayedCaseVideos { get; set; } = [];
    public HashSet<uint> PublishedCases { get; set; } = [];
    public HashSet<ulong> DecryptedEvidences { get; set; } = [];
    public HashSet<uint> ClaimedCaseRewards { get; set; } = [];
    public HashSet<uint> ObservedCollections { get; set; } = [];
    public HashSet<uint> ReadBooks { get; set; } = [];
    public Dictionary<uint, SavedUrbanMemory> UrbanMemories { get; set; } = [];
    public Dictionary<uint, HashSet<uint>> ClaimedUrbanMemoryLevels { get; set; } = [];
    public ulong TrackedCoreCollectionId { get; set; }
    public HashSet<uint> ClaimedCompendiumAwards { get; set; } = [];
    public HashSet<uint> ClaimedNewbieIds { get; set; } = [];
    public HashSet<uint> ClaimedNewbieStages { get; set; } = [];
    public Dictionary<uint, ulong> NewbieProgress { get; set; } = [];
    public HashSet<uint> UnlockedDungeonGroups { get; set; } = [];
    public Dictionary<ulong, uint> DungeonPassCounts { get; set; } = [];
    public Dictionary<ulong, SavedDungeonRewardSelection> DungeonRewardSelections { get; set; } = [];
    public Dictionary<uint, long> PatrolMonsterCooldowns { get; set; } = [];
    public ulong ActiveDungeonId { get; set; }
    public ulong ActiveDungeonPlayId { get; set; }
    public uint ActiveDungeonBattleId { get; set; }
    public uint ActiveDungeonRewardDropId { get; set; }
    public uint ActiveDungeonContinuousTimes { get; set; } = 1;
    public HashSet<uint> ClaimedAchievements { get; set; } = [];
    public HashSet<uint> ClaimedAchievementGroups { get; set; } = [];
    public Dictionary<uint, ulong> AchievementProgress { get; set; } = [];
    public uint DailyActivePoint { get; set; }
    public Dictionary<uint, uint> DailyMissionProgress { get; set; } = [];
    public HashSet<uint> ClaimedDailyMissions { get; set; } = [];
    public HashSet<uint> ClaimedDailyRewardIds { get; set; } = [];
    public Dictionary<ulong, SavedAffinityInfo> Affinities { get; set; } = [];
    public List<SavedMemoirEvent> MemoirEvents { get; set; } = [];
    public uint TotalRemainingDayGiftCnt { get; set; } = 12;
    public uint DailyInviteRemainingCnt { get; set; } = 3;
    public int LastAffinityResetDay { get; set; }
    public Dictionary<uint, SavedLetter> Letters { get; set; } = [];
    public bool LettersSeeded { get; set; }
    public bool LetterPageOpened { get; set; }
    public uint IntelLevel { get; set; } = 1;
    public ulong TotalIntelCoinEarned { get; set; }
    public Dictionary<uint, Dictionary<uint, uint>> WorldSkillTrees { get; set; } = [];
    public Dictionary<uint, uint> StoreBoughtCounts { get; set; } = [];
    public SavedBigMonthCardState BigMonthCard { get; set; } = new();
    public Dictionary<uint, List<SavedBlindboxRecord>> BlindboxDraws { get; set; } = [];

    // Progress counters consumed by GlobalEventEvaluator
    public ulong TotalStaminaSpent { get; set; }
    public ulong TotalShopBuyCount { get; set; }
    public ulong ComposeCount { get; set; }
    public ulong EquipRefineCount { get; set; }
    public ulong EquipEnchantCount { get; set; }
    public ulong ExposeSuccessCount { get; set; }
    public ulong HouseInvestCount { get; set; }
    public ulong HouseIncomeClaimCount { get; set; }
    public ulong HuntFinishCount { get; set; }
    public ulong BalatroPassCount { get; set; }
    public ulong CoffeeFinishCount { get; set; }
    public ulong HorseRaceFinishCount { get; set; }
    public ulong WantedFinishCount { get; set; }
    public HashSet<uint> WantedPassedIds { get; set; } = [];
    public HashSet<uint> UnlockedWindRoads { get; set; } = [];

    // Batch 2 states: House, Furniture, Butler, Equipment, Compose, Vehicle, Map, Newspaper
    public Dictionary<uint, SavedHouseInfo> Houses { get; set; } = [];
    public SavedHouseSysState HouseSys { get; set; } = new();
    public Dictionary<uint, uint> HouseShopBought { get; set; } = [];
    public Dictionary<uint, List<SavedFurniturePlacement>> FurniturePlacements { get; set; } = [];
    public Dictionary<uint, uint> FurnitureInventory { get; set; } = [];
    public HashSet<uint> ClaimedHouseTargetGroups { get; set; } = [];
    public HashSet<uint> ClaimedHouseInteriorTasks { get; set; } = [];
    public HashSet<uint> ClaimedHouseInteriorChapters { get; set; } = [];
    public Dictionary<uint, uint> ButlerSkills { get; set; } = [];
    public Dictionary<ulong, SavedEquipment> Equipments { get; set; } = [];
    public ulong NextEquipmentUid { get; set; } = 1;
    public HashSet<uint> UnlockedRecipes { get; set; } = [];
    public ulong EquippedVehicleUid { get; set; } = 1001;
    public int EquippedVehicleId { get; set; } = 1001;
    public int EquippedVehicleSkinId { get; set; } = 201001001;
    public Dictionary<ulong, SavedVehicle> Vehicles { get; set; } = [];
    public List<SavedMapTrackTarget> MapTrackedTargets { get; set; } = [];
    public HashSet<uint> PublishedNewspaperIds { get; set; } = [];
    public HashSet<uint> NpcInteractRecords { get; set; } = [];
    public List<uint> FavoriteGameplayIds { get; set; } = [];

    // Batch 3 states: Wanted, Balatro, HorseRace, Coffee, Hunt, SilverCreature, Profile, Social
    public SavedWantedState Wanted { get; set; } = new();
    public SavedBalatroState Balatro { get; set; } = new();
    public SavedHorseRaceState HorseRace { get; set; } = new();
    public SavedCoffeeState Coffee { get; set; } = new();
    public SavedHuntState Hunt { get; set; } = new();
    public SavedSilverCreatureState SilverCreatures { get; set; } = new();
    public SavedProfileCosmetics Profile { get; set; } = new();
    public Dictionary<uint, uint> FriendSettings { get; set; } = [];
    public Dictionary<string, string> Blackboard { get; set; } = [];
    public Dictionary<ulong, List<SavedChatMessage>> Chats { get; set; } = [];
    public HashSet<string> RedeemedCodes { get; set; } = [];
    public HashSet<uint> ClaimedFollowRewards { get; set; } = [];
    public List<uint> TextMasks { get; set; } = [];

    public PlayerLevelData Levels() => new()
    {
        TeamLevel = TeamLevel, TeamExp = TeamExp, WorldLevelCur = WorldLevel, WorldLevelMax = WorldLevel
    };
}

public interface IGameplayStore
{
    (PlayerView View, GameplayState? State) LoadGameplay(long player);
    void SaveGameplay(PlayerView view, GameplayState state, IReadOnlyDictionary<uint, long> balances, RoleProfile? transition);
}

// A detached working copy lives for one command. Neither notifications nor session effects escape
// until the player revision, inventory and gameplay data have been committed together.
public sealed class GameplayContext(OnlinePlayer player, GameplayState state, PlayerView view, ITableManager tables,
    FeatureUnlockService? unlocks = null, UnlockSnapshot? unlockBaseline = null)
{
    public OnlinePlayer Player { get; } = player;
    public GameplayState State { get; } = state;
    internal RoleProfile? Transition { get; set; }
    internal MapEntry? Map => Transition != null ? Player.PendingMap : Player.CurrentMap;
    internal bool SessionOnly { get; set; }
    internal HashSet<QuestKey> ClearedQuestVariables { get; } = [];
    internal PlayerView View { get; } = view;
    internal Dictionary<uint, long> Balances { get; } = [];
    internal (uint Minutes, uint Weather) KnownTime { get; set; } = (state.GameMinutes, state.Weather);
    private readonly Dictionary<uint, int> _reasons = [];
    private readonly List<(Cmd Id, IMessage Body)> _preNotifications = [];
    private readonly List<(Cmd Id, IMessage Body)> _notifications = [];
    private bool _unlocksAppended;
    private event Action? Committed;

    public long Count(uint id) => Balances.GetValueOrDefault(id, View.Inventory.GetValueOrDefault(id));

    public void Change(uint id, long delta, int reason)
    {
        if (!tables.TryGet<P_ItemTable>(id, out var row)) throw new RuleViolation("invalid_item");
        var current = Count(id);
        if (delta < -current) throw new RuleViolation("insufficient_items");
        var limit = row.HoldLimit == 0 ? uint.MaxValue : row.HoldLimit;
        if (delta > 0 && delta > limit - current) throw new RuleViolation(1018);
        var value = current + delta;
        if (value == View.Inventory.GetValueOrDefault(id)) Balances.Remove(id);
        else Balances[id] = value;
        _reasons[id] = reason;
    }

    public void NotifyBefore(Cmd id, IMessage body) => _preNotifications.Add((id, body));
    public void Notify(Cmd id, IMessage body) => _notifications.Add((id, body));
    internal IReadOnlyList<(Cmd Id, IMessage Body)> PreNotifications => _preNotifications;
    public void AfterCommit(Action callback) => Committed += callback;
    internal void CommitSession()
    {
        foreach (var key in ClearedQuestVariables) Player.QuestSession.Variables.Remove(key);
        Committed?.Invoke();
    }

    internal IEnumerable<(Cmd Id, IMessage Body)> Notifications(IReadOnlyDictionary<uint, int> currencies)
    {
        if (!_unlocksAppended)
        {
            _unlocksAppended = true;
            if (!SessionOnly && unlocks != null && unlockBaseline != null)
                unlocks.AppendChanges(State, unlockBaseline, _notifications);
        }
        foreach (var group in Balances.Keys.Where(id => !currencies.ContainsKey(id)).GroupBy(id => _reasons[id]))
        {
            var bag = new SC_Item_Bag_Change_Ntf { Reason = (EnmItemReason)group.Key };
            foreach (var id in group) bag.Items.Add(new CmdItem { ItemId = id, ItemNum = (uint)Balances[id] });
            yield return (Cmd.ScItemBagChangeNtf, bag);
        }
        foreach (var (id, amount) in Balances)
            if (currencies.TryGetValue(id, out var type))
                yield return (Cmd.ScMoneyUpdate, new SC_Money_Update { Type = type, Amount = amount });
        foreach (var notification in _notifications) yield return notification;
        if (KnownTime != (State.GameMinutes, State.Weather) && Transition == null)
            yield return (Cmd.ScGametimeSlipNtf, new SC_GameTime_Slip_Ntf
                { SlipToTime = State.GameMinutes, CurWeather = State.Weather });
    }
}
