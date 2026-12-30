using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using SilverPalace.Admin;
using SilverPalace.Capture;
using SilverPalace.Database;
using SilverPalace.Diagnostics;
using SilverPalace.Diagnostics.Replay;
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
using SilverPalace.Http.Services;
using SilverPalace.Logging;
using SilverPalace.Network;
using SilverPalace.Network.Handlers;
using SilverPalace.Resource;
using SilverPalace.Serialization;

namespace SilverPalace;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        if (args.Any(static a => string.Equals(a, "--replay", StringComparison.OrdinalIgnoreCase)))
            return await ReplayRunner.RunCliAsync(args);
        if (args.Any(static a => string.Equals(a, "--aot-self-test", StringComparison.OrdinalIgnoreCase)))
            return await AotSmoke.RunAsync(args);

        await RunServerAsync(args);
        return 0;
    }

    private static async Task RunServerAsync(string[] args)
    {
        var serverConfigPath = Path.Combine(AppContext.BaseDirectory, "config", "server.json");
        EnsureDefaultConfig(serverConfigPath);
        SpLogger.Initialize(Path.Combine(AppContext.BaseDirectory, "latest.log"));

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        AotJson.ConfigureHttp(builder.Services);
        builder.Configuration.AddJsonFile(serverConfigPath, optional: true, reloadOnChange: false);
        var localConfigPath = Path.Combine(AppContext.BaseDirectory, "config", "server.local.json");
        builder.Configuration.AddJsonFile(localConfigPath, optional: true, reloadOnChange: false);
        builder.Configuration.AddCommandLine(args);

        var config = builder.Configuration;
        var logOptions = new LogOptions();
        config.GetSection(LogOptions.SectionName).Bind(logOptions);
        SpLogger.Options = logOptions;

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(new SpLoggerProvider(LogLevel.Information));

        var capture = new CaptureOptions();
        config.GetSection(CaptureOptions.SectionName).Bind(capture);
        var dispatch = new DispatchOptions();
        config.GetSection(DispatchOptions.SectionName).Bind(dispatch);
        var admin = new AdminOptions();
        config.GetSection(AdminOptions.SectionName).Bind(admin);
        var mailOptions = new MailOptions();
        config.GetSection(MailOptions.SectionName).Bind(mailOptions);
        mailOptions.EnsureFileExists(AppContext.BaseDirectory);

        var port = config.GetValue("Port", 5186);
        if (port is < 1 or > 65535) throw new ArgumentException("--port must be in 1..65535");
        var silverEnabled = config.GetValue("SilverNet:Enabled", true);
        var silverPort = config.GetValue("SilverNet:Port", 30028);
        var silverUdpEnabled = config.GetValue("SilverNet:UdpEnabled", true);
        var silverUdpPortText = config["SilverNet:UdpPort"];
        int? silverUdpPort = int.TryParse(silverUdpPortText, out var parsedUdpPort) ? parsedUdpPort : null;
        if (silverEnabled)
        {
            if (silverPort is < 0 or > 65535 || silverPort == port)
                throw new ArgumentException("SilverNet:Port must be in 0..65535 and distinct from the HTTP port.");
            if (silverUdpPort is < 0 or > 65535)
                throw new ArgumentException("SilverNet:UdpPort must be in 0..65535.");
            dispatch.SilverPort = silverPort;
        }
        admin.TcpPort = silverPort;
        admin.DispatchPort = port;
        if (string.IsNullOrWhiteSpace(admin.ConfigPath))
            admin.ConfigPath = serverConfigPath;

        var bindText = config["BindAddress"];
        var bindAddress = bindText is "*" or "0.0.0.0"
            ? IPAddress.Any
            : (IPAddress.TryParse(bindText, out var parsedBind) ? parsedBind : IPAddress.Loopback);
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(bindAddress, port);
            server.Limits.MaxRequestBodySize = Math.Max(4L * 1024 * 1024, capture.Enabled ? capture.MaxRequestBytes : 0L);
        });

        var directory = ResolveSnapshot(config["snapshot"]);
        var explicitData = config["data"];
        var useSelfContainedPaths = string.IsNullOrWhiteSpace(explicitData);
        var dataRoot = useSelfContainedPaths
            ? AppContext.BaseDirectory
            : Path.GetFullPath(explicitData!);

        if (string.IsNullOrWhiteSpace(dispatch.LysKeyFile))
            dispatch.LysKeyFile = useSelfContainedPaths
                ? Path.Combine(AppContext.BaseDirectory, "config", "lys-server-key.pem")
                : Path.Combine(dataRoot, "lys-server-key.pem");
        if (string.IsNullOrWhiteSpace(dispatch.HotUpdateCacheDirectory))
            dispatch.HotUpdateCacheDirectory = useSelfContainedPaths
                ? Path.Combine(AppContext.BaseDirectory, "cache", "hotupdate")
                : Path.Combine(dataRoot, "hotupdate");
        if (string.IsNullOrWhiteSpace(admin.DataDirectory))
            admin.DataDirectory = useSelfContainedPaths
                ? Path.Combine(AppContext.BaseDirectory, "AdminData")
                : Path.Combine(dataRoot, "admin");

        if (capture.Enabled)
        {
            capture.DataDirectory = string.IsNullOrWhiteSpace(capture.DataDirectory)
                ? (useSelfContainedPaths
                    ? Path.Combine(AppContext.BaseDirectory, "cache", "capture")
                    : Path.Combine(dataRoot, "capture"))
                : Path.GetFullPath(capture.DataDirectory);
            capture.Validate();
            builder.Services.AddSingleton(capture);
            builder.Services.AddSingleton(_ =>
            {
                var handler = new SocketsHttpHandler
                {
                    AutomaticDecompression = DecompressionMethods.All,
                    AllowAutoRedirect = false,
                    UseProxy = capture.UseProxy,
                    ConnectTimeout = TimeSpan.FromSeconds(Math.Min(capture.TimeoutSeconds, 15)),
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                };
                return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(capture.TimeoutSeconds) };
            });
            builder.Services.AddSingleton<CaptureStore>();
            builder.Services.AddSingleton<LysCaptureService>();
        }

        var preload = config.GetSection("Tables:Preload").Get<string[]>() ?? [];
        var catalog = ResourceCatalog.Load(directory, preload);
        var hotUpdate = HotUpdateCatalog.LoadOrEmpty(directory);
        var dbName = config["Mongo:Database"] ?? "silverpalace";
        var mongoUri = config["Mongo:Uri"];
        var mongoPort = int.TryParse(config["Mongo:Port"], out var parsedMongoPort) ? parsedMongoPort : 27286;
        using var mongo = string.IsNullOrWhiteSpace(mongoUri)
            ? MongoRuntime.Start(dataRoot, mongoPort, config["Mongo:Executable"], dbName)
            : MongoRuntime.Connect(mongoUri, dbName);
        var store = new MongoPlayerStore(mongo.Database, catalog.ContentHash);
        var accountStore = new MongoAccountStore(mongo.Database, TimeProvider.System);
        var productCatalog = new SdkProductCatalog(catalog.Tables);
        var paymentOrders = new LocalPaymentOrderStore(mongo.Database, TimeProvider.System);

        builder.Services.AddSingleton(mongo);
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton(hotUpdate);
        builder.Services.AddSingleton<HotUpdateManifestService>();
        builder.Services.AddSingleton(catalog.Tables);
        builder.Services.AddSingleton<ITableManager>(catalog.Tables);
        builder.Services.AddSingleton(dispatch);
        builder.Services.AddSingleton(mailOptions);
        builder.Services.AddSingleton(productCatalog);
        builder.Services.AddSingleton(paymentOrders);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<IPlayerStore>(store);
        builder.Services.AddSingleton<IRoleStore>(store);
        builder.Services.AddSingleton<IGameplayStore>(store);
        builder.Services.AddSingleton(accountStore);
        builder.Services.AddSingleton<IAccountStore>(accountStore);
        builder.Services.AddSingleton<LysKeyRing>();
        builder.Services.AddSingleton<IdentityTokenIssuer>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<WorldSessions>();
        builder.Services.AddSingleton<PlayerDispatcher>();
        builder.Services.AddSingleton<PlayerService>();
        builder.Services.AddSingleton<ConnectionRegistry>();
        builder.Services.AddSingleton<LoginService>();
        builder.Services.AddSingleton<MapService>();
        builder.Services.AddSingleton<QuestService>();
        builder.Services.AddSingleton<CharacterService>();
        builder.Services.AddSingleton<MotiveService>();
        builder.Services.AddSingleton<TeamService>();
        builder.Services.AddSingleton<BattleService>();
        builder.Services.AddSingleton(services => new ActivityScheduleService(
            services.GetRequiredService<ITableManager>(),
            services.GetRequiredService<TimeProvider>(),
            Path.Combine(AppContext.BaseDirectory, "config", "activity-schedule.json")));
        builder.Services.AddSingleton(services => new GachaScheduleService(
            services.GetRequiredService<ITableManager>(),
            services.GetRequiredService<TimeProvider>(),
            Path.Combine(AppContext.BaseDirectory, "config", "gacha-schedule.json")));
        builder.Services.AddSingleton<GameplayService>();
        builder.Services.AddSingleton<GameHandlers>();
        builder.Services.AddSingleton<CommandRouter>();
        if (silverEnabled)
        {
            builder.Services.AddHostedService(services => new SilverGateway(
                silverPort,
                services.GetRequiredService<CommandRouter>(),
                services.GetRequiredService<ILogger<SilverGateway>>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ConnectionRegistry>(),
                bindAddress,
                silverUdpEnabled,
                silverUdpPort));
        }
        builder.Services.AddHostedService<SessionCleanup>();
        builder.Services.AddHostedService<DatabaseMonitor>();

        builder.Services.AddSingleton(admin);
        builder.Services.AddSingleton<AdminCatalog>();
        builder.Services.AddSingleton<AdminAudit>();
        builder.Services.AddSingleton<AdminBackups>();
        builder.Services.AddSingleton<AdminCommands>();
        if (admin.Enabled)
            builder.Services.AddHostedService<AdminServer>();
        builder.Services.AddHostedService<ConsoleCommandService>();

        await using var app = builder.Build();
        SpLogger.Info($"Protobuf snapshot {catalog.Version} at {directory}, {catalog.TableCount} tables, {catalog.Commands.Count} commands, HotUpdate={(hotUpdate.HasManifest ? hotUpdate.Version : "none")} ({hotUpdate.FileInfo.Count} files, {hotUpdate.PakKeys.Count} pakKeys).", "Server");
        var silverUdpDisplay = silverEnabled && silverUdpEnabled ? (silverUdpPort ?? silverPort) : 0;
        SpLogger.Info($"MongoDB {dbName} ({(mongo.IsLocal ? Path.Combine(dataRoot, "MongoDB") : "external")}), HTTP Dispatch on http://{bindAddress}:{port}, SilverNet TCP on {bindAddress}:{silverPort}, UDP on {(silverUdpDisplay > 0 ? $"{bindAddress}:{silverUdpDisplay}" : "disabled")}", "Server");
        SpLogger.Info($"Lys server public key (P-256 SPKI Base64): {app.Services.GetRequiredService<LysKeyRing>().ServerPublicKeyBase64}", "Server");
        foreach (var name in catalog.Tables.PreloadNames)
            SpLogger.Info($"Preloaded {name}: {catalog.Tables.Rows(name).Count} rows", "Resource");
        if (catalog.Coverage != "installed-paks")
            SpLogger.Warn($"Snapshot coverage: {catalog.Coverage}. Patch precedence is unverified.", "Resource");

        // AP-style HTTP Dispatch communication logger middleware.
        app.Use(async (context, next) =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await next(context);
            }
            finally
            {
                sw.Stop();
                SpLogger.HttpDispatch(context.Request.Method, context.Request.Path.Value ?? "/",
                    context.Response.StatusCode, sw.Elapsed.TotalMilliseconds);
            }
        });

        app.MapDevelopmentApi(catalog);
        if (dispatch.Enabled) app.MapDispatchRoutes();
        if (capture.Enabled) app.MapCaptureApi();

        if (config.GetValue<bool>("open") && admin.Enabled)
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                try { Process.Start(new ProcessStartInfo($"http://127.0.0.1:{admin.Port}/") { UseShellExecute = true }); }
                catch (Exception e) { SpLogger.Warn($"Could not open browser: {e.Message}", "Server"); }
            });

        try
        {
            await app.RunAsync();
        }
        finally
        {
            SpLogger.Close();
        }
    }

    private static void EnsureDefaultConfig(string targetPath)
    {
        if (File.Exists(targetPath)) return;
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var source = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (File.Exists(source))
        {
            File.Copy(source, targetPath, overwrite: false);
            return;
        }
        File.WriteAllText(targetPath, """
            {
              "Port": 5186,
              "BindAddress": "127.0.0.1",
              "Admin": { "Enabled": true, "Port": 5187 },
              "SilverNet": { "Enabled": true, "Port": 30028 },
              "LogOptions": { "Packets": true, "PacketWarnings": true, "PacketBodies": false, "PacketPing": false, "HttpRequests": true },
              "Dispatch": { "Enabled": true, "AutoCreateAccount": true },
              "Mongo": { "Port": 27286, "Database": "silverpalace", "Executable": "" },
              "Mail": { "EnableStarterMails": true, "StarterMailsFile": "config/starter-mails.json" }
            }
            """);
    }

    private static string ResolveSnapshot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var localResources = Path.Combine(AppContext.BaseDirectory, "Resources");
        if (File.Exists(Path.Combine(localResources, "Snapshot.json"))) return localResources;
        var bundled = Path.Combine(AppContext.BaseDirectory, "snapshot");
        if (Directory.Exists(bundled)) return bundled;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "Resources");
            if (File.Exists(Path.Combine(candidate, "Snapshot.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("Resources/Snapshot.json not found. Use --snapshot <directory>.");
    }
}
