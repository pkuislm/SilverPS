using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MongoDB.Driver;
using SilverPalace.Database;
using SilverPalace.Game.Battle;
using SilverPalace.Game.Characters;
using SilverPalace.Game.Login;
using SilverPalace.Game.Motives;
using SilverPalace.Game.Player;
using SilverPalace.Game.Quests;
using SilverPalace.Game.Systems;
using SilverPalace.Game.Teams;
using SilverPalace.Game.World;
using SilverPalace.Http;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;

namespace SilverPalace.Diagnostics.Replay;

public sealed record ReplayCommandStat(uint CmdId, string Name, int Total, int Pass, int Warn, int Missing, int Fail);

public sealed record ReplayRunReport(
    string CapturePath,
    string CaptureName,
    ReplaySeedSummary Seed,
    int TotalTransactions,
    int PassCount,
    int WarnCount,
    int MissingCount,
    int FailCount,
    double ElapsedMs,
    IReadOnlyList<ReplayCommandStat> CommandStats,
    IReadOnlyList<ReplayTxResult> Results);

public static class ReplayRunner
{
    public static async Task<int> RunCliAsync(string[] args)
    {
        var target = GetArgValue(args, "--replay");
        if (string.IsNullOrWhiteSpace(target))
        {
            Console.Error.WriteLine("Usage: SPServer --replay <capture.jsonl | directory> [--report out.html] [--json out.jsonl] [--max-tx N] [--keep-db] [--strict-missing] [--no-seed] [--no-rng-sync] [--snapshot path]");
            return 2;
        }

        var options = new ReplayOptions
        {
            SeedState = !args.Contains("--no-seed"),
            RngSync = !args.Contains("--no-rng-sync"),
            StrictMissing = args.Contains("--strict-missing"),
            KeepDatabase = args.Contains("--keep-db"),
            ReportHtmlPath = GetArgValue(args, "--report") ?? Path.Combine(AppContext.BaseDirectory, "cache", "replay", "replay-report.html"),
            ReportJsonlPath = GetArgValue(args, "--json")
        };
        if (int.TryParse(GetArgValue(args, "--max-tx"), out var maxTx) && maxTx > 0)
            options.MaxTransactions = maxTx;

        var snapshotDir = ResolveSnapshot(GetArgValue(args, "--snapshot"));
        var catalog = ResourceCatalog.Load(snapshotDir);
        var hotUpdate = HotUpdateCatalog.LoadOrEmpty(snapshotDir);

        var files = ResolveCaptureFiles(target);
        if (files.Count == 0)
        {
            Console.Error.WriteLine($"[Replay] No non-empty .jsonl captures found at: {target}");
            return 2;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"sp-replay-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var reports = new List<ReplayRunReport>(files.Count);
        try
        {
            using var mongo = MongoRuntime.Start(tempDir, port: 0, name: "sp_replay");
            for (var i = 0; i < files.Count; i++)
            {
                var dbName = $"sp_replay_{i}_{Guid.NewGuid():N}";
                var db = mongo.Database.Client.GetDatabase(dbName);
                try
                {
                    Console.WriteLine($"[Replay] ({i + 1}/{files.Count}) Loading {files[i]} ...");
                    var report = await ExecuteCaptureAsync(files[i], catalog, hotUpdate, db, options);
                    reports.Add(report);
                    Console.WriteLine(
                        $"[Replay] {report.CaptureName}: tx={report.TotalTransactions} PASS={report.PassCount} WARN={report.WarnCount} MISSING={report.MissingCount} FAIL={report.FailCount} ({report.ElapsedMs:F0} ms)");
                    if (report.Seed.Seeded)
                    {
                        Console.WriteLine(
                            $"[Replay]   Seed role={report.Seed.RoleId} map={report.Seed.MapId} chars={report.Seed.OwnedCharacters} items={report.Seed.Items} quests={report.Seed.ActiveQuests}/{report.Seed.FinishedQuests} subRegions={report.Seed.UnlockedSubRegions}");
                    }
                    else
                    {
                        Console.WriteLine($"[Replay]   Seed skipped: {report.Seed.Reason}");
                    }
                }
                finally
                {
                    if (!options.KeepDatabase)
                        try { mongo.Database.Client.DropDatabase(dbName); } catch { }
                }
            }
        }
        finally
        {
            if (!options.KeepDatabase)
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        if (!string.IsNullOrWhiteSpace(options.ReportHtmlPath))
        {
            ReplayHtmlReport.Write(options.ReportHtmlPath, reports);
            Console.WriteLine($"[Replay] HTML report written to: {Path.GetFullPath(options.ReportHtmlPath)}");
        }

        if (!string.IsNullOrWhiteSpace(options.ReportJsonlPath))
        {
            WriteJsonlReport(options.ReportJsonlPath, reports);
            Console.WriteLine($"[Replay] JSONL report written to: {Path.GetFullPath(options.ReportJsonlPath)}");
        }

        var totalFail = reports.Sum(r => r.FailCount);
        var totalMissing = reports.Sum(r => r.MissingCount);
        return totalFail > 0 || (options.StrictMissing && totalMissing > 0) ? 1 : 0;
    }

    public static async Task<ReplayRunReport> ExecuteCaptureAsync(
        string capturePath,
        ResourceCatalog catalog,
        HotUpdateCatalog hotUpdate,
        IMongoDatabase db,
        ReplayOptions options)
    {
        var sw = Stopwatch.StartNew();
        var capture = CaptureLoader.Load(capturePath, catalog);
        var initialTime = capture.StartTimestampUs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(capture.StartTimestampUs / 1000)
            : DateTimeOffset.UtcNow;
        var clock = new ReplayTimeProvider(initialTime);

        var playerStore = new MongoPlayerStore(db, catalog.ContentHash);
        var accountStore = new MongoAccountStore(db, clock);

        var seed = options.SeedState
            ? ReplayStateSeeder.TrySeedFromCapture(capture, db, catalog, clock)
            : new ReplaySeedSummary(false, "已禁用初始快照注入 (--no-seed)", 0, "", 0, 0, 0, 0, 0, 0, 0);

        var world = new WorldSessions(clock);
        await using var dispatcher = new PlayerDispatcher();
        var maps = new MapService(catalog.Tables);
        var characters = new CharacterService(catalog.Tables);
        var motives = new MotiveService(catalog.Tables, characters, clock);
        var quests = new QuestService(catalog.Tables, clock, characters, motives);
        var teams = new TeamService(catalog.Tables, characters);
        var battle = new BattleService(catalog.Tables, characters, clock);
        var tempConfigDir = Path.Combine(Path.GetTempPath(), $"sp-replay-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempConfigDir);
        try
        {
            var activitySchedule = new ActivityScheduleService(catalog.Tables, clock, Path.Combine(tempConfigDir, "activity-schedule.json"));
            var gachaSchedule = new GachaScheduleService(catalog.Tables, clock, Path.Combine(tempConfigDir, "gacha-schedule.json"));
            var gameplay = new GameplayService(playerStore, catalog.Tables, quests, characters, teams, motives, clock, new MailOptions(), activitySchedule, gachaSchedule);
            var login = new LoginService(playerStore, dispatcher, world, catalog.Tables, clock);
            var dispatch = new DispatchOptions { WorldId = capture.RecordedWorldId, AutoCreateAccount = true };
            var handlers = new GameHandlers(login, maps, gameplay, catalog.Tables, clock, accountStore, dispatch);
            var router = new CommandRouter(catalog, login, handlers, gameplay, motives, battle, new SdkProductCatalog(catalog.Tables), null, hotUpdate);

            using var session = router.Open(1);
            var limit = options.MaxTransactions > 0
                ? Math.Min(options.MaxTransactions, capture.Transactions.Count)
                : capture.Transactions.Count;

            var results = new List<ReplayTxResult>(limit);
            var roleId = capture.RecordedRoleId ?? 0;
            for (var i = 0; i < limit; i++)
            {
                var tx = capture.Transactions[i];
                clock.AdvanceTo(tx.Request.TimestampUs);
                try
                {
                    using var rngScope = ReplayRngContext.Activate(tx, options.RngSync);
                    var actual = await router.DispatchAsync(session, tx.Request.Package);
                    results.Add(ReplayDiffEngine.Compare(tx, actual, catalog, roleId, capture.RecordedWorldId, options.StrictMissing));
                }
                catch (Exception ex)
                {
                    results.Add(ReplayDiffEngine.Compare(tx, [], catalog, roleId, capture.RecordedWorldId, options.StrictMissing, ex.Message));
                }
            }

            sw.Stop();
            var stats = results
                .GroupBy(r => (r.RequestCmdId, r.RequestCmdName))
                .OrderByDescending(g => g.Count(x => x.Verdict == ReplayVerdict.Fail))
                .ThenByDescending(g => g.Count(x => x.Verdict == ReplayVerdict.Missing))
                .ThenBy(g => g.Key.RequestCmdId)
                .Select(g => new ReplayCommandStat(
                    g.Key.RequestCmdId,
                    g.Key.RequestCmdName,
                    g.Count(),
                    g.Count(x => x.Verdict == ReplayVerdict.Pass),
                    g.Count(x => x.Verdict == ReplayVerdict.Warn),
                    g.Count(x => x.Verdict == ReplayVerdict.Missing),
                    g.Count(x => x.Verdict == ReplayVerdict.Fail)))
                .ToList();

            return new ReplayRunReport(
                capture.FilePath,
                capture.FileName,
                seed,
                results.Count,
                results.Count(r => r.Verdict == ReplayVerdict.Pass),
                results.Count(r => r.Verdict == ReplayVerdict.Warn),
                results.Count(r => r.Verdict == ReplayVerdict.Missing),
                results.Count(r => r.Verdict == ReplayVerdict.Fail),
                sw.Elapsed.TotalMilliseconds,
                stats,
                results);
        }
        finally
        {
            try { Directory.Delete(tempConfigDir, recursive: true); } catch { }
        }
    }

    public static List<string> ResolveCaptureFiles(string target)
    {
        var full = Path.GetFullPath(target.Trim().Trim('"'));
        if (File.Exists(full))
            return [full];
        if (!Directory.Exists(full))
            return [];
        return Directory.EnumerateFiles(full, "*.jsonl", SearchOption.TopDirectoryOnly)
            .Where(static p => new FileInfo(p).Length > 0)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal sealed record ReplayJsonlRow(
        string File,
        int Tx,
        int Pkt,
        uint Cmd,
        string Name,
        string Verdict,
        uint? ExpectedReply,
        uint? ActualReply,
        int? ExpectedCode,
        int? ActualCode,
        string Summary);

    private static void WriteJsonlReport(string path, IReadOnlyList<ReplayRunReport> reports)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var writer = new StreamWriter(full, append: false, new UTF8Encoding(false));
        foreach (var r in reports)
        {
            foreach (var tx in r.Results)
            {
                writer.WriteLine(SilverPalace.Serialization.AotJson.Serialize(new ReplayJsonlRow(
                    r.CaptureName,
                    tx.TxIndex,
                    tx.PacketIndex,
                    tx.RequestCmdId,
                    tx.RequestCmdName,
                    tx.Verdict.ToString(),
                    tx.ExpectedReplyCmdId,
                    tx.ActualReplyCmdId,
                    tx.ExpectedResultCode,
                    tx.ActualResultCode,
                    tx.Summary), SilverPalace.Serialization.AotJson.Camel));
            }
        }
    }

    private static string ResolveSnapshot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var local = Path.Combine(AppContext.BaseDirectory, "Resources");
        if (File.Exists(Path.Combine(local, "Snapshot.json"))) return local;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "Resources");
            if (File.Exists(Path.Combine(candidate, "Snapshot.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("Resources/Snapshot.json not found. Pass --snapshot <path>.");
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
