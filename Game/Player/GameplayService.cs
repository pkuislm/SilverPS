using Pb.Resource;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Resource;

namespace SilverPalace.Game.Player;

public sealed class GameplayService
{
    private readonly IGameplayStore _store;
    private readonly ITableManager _tables;
    private readonly QuestService _quests;
    private readonly CharacterService _characters;
    private readonly TeamService _teams;

    public GameplayService(IGameplayStore store, ITableManager tables, QuestService quests,
        CharacterService characters, TeamService teams,
        MotiveService? motives = null, TimeProvider? clock = null, MailOptions? mailOptions = null,
        ActivityScheduleService? activitySchedule = null, GachaScheduleService? gachaSchedule = null)
    {
        _store = store;
        _tables = tables;
        _quests = quests;
        _characters = characters;
        _teams = teams;
        var time = clock ?? TimeProvider.System;
        var motiveService = motives ?? new MotiveService(tables, characters, time);
        var resolvedMail = mailOptions ?? new MailOptions();
        var evaluator = new GlobalEventEvaluator(tables);
        Evaluator = evaluator;
        ActivitySchedule = activitySchedule ?? new ActivityScheduleService(tables, time);
        GachaSchedule = gachaSchedule ?? new GachaScheduleService(tables, time);
        Drops = new DropService(tables, characters, motiveService);
        Regions = new RegionProgressService(tables, Drops);
        Unlocks = new FeatureUnlockService(tables, evaluator, Regions);
        Collections = new CollectionService(tables, Drops, time, Regions);
        Mails = new MailService(resolvedMail, Drops, time);
        Activities = new ActivityService(tables, Drops, time, ActivitySchedule);
        Expose = new ExposeService();
        PatrolMonsters = new PatrolMonsterPositionCatalog(tables, clock: time);
        House = new HouseService(tables, Drops, evaluator, Regions, time);
        Equipment = new EquipmentService(tables, Drops, motiveService);
        Drops.TryGrantEquipment = Equipment.TryGrant;
        Wanted = new WantedService();
        Balatro = new BalatroService();
        HorseRace = new HorseRaceService();
        Coffee = new CoffeeService(tables);
        SubModes = new SubModesService();
        Progression = new ProgressionSystemsService(tables, Drops, Regions, ActivitySchedule, time, evaluator)
        {
            StartQuest = (ctx, key) => _quests.TryStartQuest(ctx, key),
            NotifyExternalQuestEvent = _quests.NotifyExternalEvent,
            ActivateDungeonTeam = _teams.ActivateDungeonTeam
        };
        Gacha = new GachaService(tables, quests, characters, motiveService, GachaSchedule);
        _quests.OnStepOrQuestCompleted = (ctx, key, stepId, finished) =>
        {
            Collections.OnQuestProgress(ctx, key, stepId, finished);
            Regions.OnQuestProgress(ctx, key, stepId, finished);
            Progression.OnQuestProgress(ctx, key, stepId, finished);
        };
        _quests.OnSavepointUnlockedOrSynced = Regions.OnSavepointTouched;
        Currencies = tables.Rows<P_MoneyTable>()
            .Where(static m => m.ItemID != 0)
            .ToDictionary(static m => m.ItemID, static m => m.MoneyType);
    }

    public QuestService Quests => _quests;
    public CharacterService Characters => _characters;
    public TeamService Teams => _teams;
    public GlobalEventEvaluator Evaluator { get; }
    public FeatureUnlockService Unlocks { get; }
    public DropService Drops { get; }
    public RegionProgressService Regions { get; }
    public CollectionService Collections { get; }
    public MailService Mails { get; }
    public ActivityScheduleService ActivitySchedule { get; }
    public ActivityService Activities { get; }
    public ExposeService Expose { get; }
    public PatrolMonsterPositionCatalog PatrolMonsters { get; }
    public HouseService House { get; }
    public EquipmentService Equipment { get; }
    public WantedService Wanted { get; }
    public BalatroService Balatro { get; }
    public HorseRaceService HorseRace { get; }
    public CoffeeService Coffee { get; }
    public SubModesService SubModes { get; }
    public ProgressionSystemsService Progression { get; }
    public GachaScheduleService GachaSchedule { get; }
    public GachaService Gacha { get; }
    public IReadOnlyDictionary<uint, int> Currencies { get; }

    // Called inside LoginService.WithPlayer. Each command sees a single player revision, including
    // inventory changes from the development adapter. Missing state denotes a pre-gameplay save.
    public T Execute<T>(OnlinePlayer player, bool write, Func<GameplayContext, T> handle)
    {
        var (view, state) = _store.LoadGameplay(player.Id);
        var initializing = state == null;
        var genderHealed = false;
        if (state == null)
        {
            state = new GameplayState();
            _characters.Initialize(state, player.Profile.Gender);
            _teams.Initialize(state);
            _quests.Initialize(state);
            state.UnlockedFeatures.UnionWith(Unlocks.EvaluateFeatures(state));
        }
        else
        {
            genderHealed = _characters.SyncProtagonistGender(state, player.Profile.Gender);
        }
        var mailsSeeded = Mails.EnsureStarterMails(state);
        var signInUpdated = Activities.EnsureDailySignIn(state);
        var regionsHealed = Regions.EnsureInitialized(state, player.Profile);
        var affinityReset = Diagnostics.Replay.ReplayRngContext.Current == null && Progression.EnsureAffinityDailyReset(state);
        var unlockBaseline = write ? Unlocks.Capture(state) : null;
        var context = new GameplayContext(player, state, view, _tables, Unlocks, unlockBaseline);
        var result = handle(context);
        if (write && !context.SessionOnly && Diagnostics.Replay.ReplayRngContext.Current == null)
        {
            Progression.SyncNewbieProgress(context);
            Progression.SyncAchievements(context);
            Progression.SyncLetters(context, push: true);
        }
        if (Diagnostics.Replay.ReplayRngContext.Current?.TryTakePushedMails(out var pushedMails) == true)
        {
            foreach (var m in pushedMails)
            {
                if (state.Mails.Any(x => x.MailId == m.MailId)) continue;
                var content = m.Contents.FirstOrDefault();
                var sm = new SavedMail
                {
                    MailId = m.MailId,
                    Important = m.Important,
                    Open = m.Open,
                    HasRcvAttach = m.HasRcvAttach,
                    Time = m.Time,
                    ExpireTime = m.ExpireTime,
                    Type = m.Type,
                    TemplateId = m.TemplateId,
                    Language = content?.Language.ToStringUtf8() ?? "zh_CN",
                    Title = content?.Title.ToStringUtf8() ?? "",
                    Sender = content?.From.ToStringUtf8() ?? "",
                    Content = content?.Content.ToStringUtf8() ?? ""
                };
                foreach (var item in m.Items)
                    sm.Items.Add(new SavedMailItem(item.ItemId, item.Count));
                state.Mails.Add(sm);
                if (m.MailId >= state.NextMailId)
                    state.NextMailId = m.MailId + 1;
                mailsSeeded = true;
            }
        }
        var liveSyncApplied = false;
        if (player.HasDirtyLiveSync)
        {
            if (player.LastWorldLocation is { } syncedLoc)
            {
                state.LastWorldLocation = syncedLoc;
                liveSyncApplied = true;
            }
            if (player.TeamSession.Active is null &&
                player.LastSyncedMemberSlot is >= 1 and <= 4 and uint slot &&
                state.Teams.Normal.TryGetValue(state.Teams.Current, out var curTeam) &&
                curTeam.Members.ContainsKey(slot))
            {
                state.Teams.Foreground = slot;
                liveSyncApplied = true;
            }
        }
        var shouldSave = initializing || genderHealed || mailsSeeded || signInUpdated || regionsHealed || affinityReset || (write && !context.SessionOnly);
        if (shouldSave)
            _store.SaveGameplay(view, state, context.Balances, context.Transition);
        if (shouldSave && liveSyncApplied)
            player.HasDirtyLiveSync = false;
        context.CommitSession();
        return result;
    }

    public void FlushLiveSync(OnlinePlayer player)
    {
        if (!player.HasDirtyLiveSync) return;
        Execute(player, write: true, static _ => true);
    }
}
