using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MongoDB.Bson;
using MongoDB.Driver;
using SilverPalace.Serialization;

namespace SilverPalace.Database;

/// <summary>Owns one local database process, or just a client for an explicitly configured deployment.</summary>
public sealed class MongoRuntime : IDisposable
{
    private const string SetName = "palaceLocal";
    private readonly MongoClient _client;
    private readonly Process? _process;
    private readonly IDisposable? _job;
    private int _disposed;

    public IMongoDatabase Database { get; }
    public bool IsLocal => _process != null;
    public bool HasExited => _process?.HasExited == true;

    private MongoRuntime(MongoClient client, string name, Process? process = null, IDisposable? job = null)
    {
        _client = client;
        _process = process;
        _job = job;
        Database = client.GetDatabase(name);
    }

    public static MongoRuntime Connect(string uri, string name)
    {
        BsonAot.ConfigureDefaults();
        var settings = MongoClientSettings.FromConnectionString(uri);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(8);
        var client = new MongoClient(settings);
        try
        {
            var hello = Admin(client, new BsonDocument("hello", 1));
            if (!hello.Contains("setName") && hello.GetValue("msg", "") != "isdbgrid")
                throw new InvalidOperationException("Player transactions need a replica set or mongos.");
            return new MongoRuntime(client, name);
        }
        catch { client.Dispose(); throw; }
    }

    public static MongoRuntime Start(string directory, int port, string? executable = null, string name = "silverpalace")
    {
        BsonAot.ConfigureDefaults();
        var binary = Locate(executable);
        using (var probe = new TcpListener(IPAddress.Loopback, port))
        {
            probe.ExclusiveAddressUse = true;
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        var root = Directory.CreateDirectory(directory).FullName;
        var dbPath = Directory.CreateDirectory(Path.Combine(root, "MongoDB")).FullName;
        var log = Path.Combine(dbPath, "mongod.log");
        var start = new ProcessStartInfo(binary)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            ArgumentList =
            {
                "--dbpath", dbPath, "--logpath", log, "--logappend", "--bind_ip", "127.0.0.1",
                "--port", port.ToString(), "--replSet", SetName, "--oplogSize", "64",
                "--wiredTigerCacheSizeGB", "0.25"
            }
        };
        var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {binary}");
        IDisposable? job = null;
        MongoClient? client = null;
        try
        {
            if (OperatingSystem.IsWindows()) job = ChildJob.Attach(child);
            client = new MongoClient(new MongoClientSettings
            {
                Server = new MongoServerAddress("127.0.0.1", port), DirectConnection = true,
                ServerSelectionTimeout = TimeSpan.FromSeconds(3),
                ConnectTimeout = TimeSpan.FromSeconds(2),
                HeartbeatInterval = TimeSpan.FromSeconds(1)
            });
            Initialize(client, child, port, log);
            return new MongoRuntime(client, name, child, job);
        }
        catch
        {
            client?.Dispose();
            if (!child.HasExited) child.Kill();
            child.WaitForExit(5000);
            child.Dispose();
            job?.Dispose();
            throw;
        }
    }

    private static string Locate(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            configured = Environment.GetEnvironmentVariable("PALACE_MONGOD");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var local = Path.Combine(AppContext.BaseDirectory, "mongod.exe");
        if (File.Exists(local)) return local;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            if (!File.Exists(Path.Combine(d.FullName, "SilverPalacePS.sln"))) continue;
            var shared = Path.Combine(d.FullName, "mongod.exe");
            if (File.Exists(shared)) return shared;
        }
        throw new FileNotFoundException("Place mongod.exe beside SilverPalacePS.sln or SPServer.exe or set PALACE_MONGOD.");
    }

    private static BsonDocument Admin(MongoClient client, BsonDocument command) =>
        client.GetDatabase("admin").RunCommand<BsonDocument>(command);

    private static void Initialize(MongoClient client, Process child, int port, string log)
    {
        var timer = Stopwatch.StartNew();
        var initiated = false;
        while (timer.Elapsed < TimeSpan.FromSeconds(35))
        {
            if (child.HasExited)
                throw new InvalidOperationException($"mongod exited with code {child.ExitCode}. See {log}");
            try
            {
                var hello = Admin(client, new BsonDocument("hello", 1));
                if (hello.GetValue("setName", "") == SetName && hello["isWritablePrimary"].AsBoolean)
                {
                    VerifyOwner(client, child);
                    return;
                }
                if (!initiated && !hello.Contains("setName"))
                {
                    VerifyOwner(client, child);
                    var config = new BsonDocument
                    {
                        { "_id", SetName },
                        { "members", new BsonArray { new BsonDocument { { "_id", 0 }, { "host", $"localhost:{port}" } } } }
                    };
                    try { Admin(client, new BsonDocument("replSetInitiate", config)); }
                    catch (MongoCommandException ex) when (ex.Code == 23) { /* already initialized */ }
                    initiated = true;
                }
            }
            catch (TimeoutException) { /* The server is still starting. */ }
            catch (MongoDB.Driver.MongoConnectionException) { /* Waiting for the first handshake. */ }
            Thread.Sleep(150);
        }
        throw new TimeoutException($"MongoDB did not become primary. Keep the original port for an existing data directory. See {log}");
    }

    private static void VerifyOwner(MongoClient client, Process child)
    {
        var status = Admin(client, new BsonDocument("serverStatus", 1));
        if (child.HasExited || status["pid"].ToInt64() != child.Id)
            throw new InvalidOperationException("The MongoDB listener belongs to a different process.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            if (_process is null || _process.HasExited) return;
            try
            {
                VerifyOwner(_client, _process);
                Admin(_client, new BsonDocument { { "shutdown", 1 }, { "force", true }, { "timeoutSecs", 1 } });
            }
            catch (Exception ex) when (ex is MongoException or TimeoutException or InvalidOperationException)
            {
                // A normal shutdown closes the connection before the reply.
            }
            if (!_process.WaitForExit(15000))
            {
                _process.Kill();
                _process.WaitForExit(5000);
            }
        }
        finally
        {
            _client.Dispose();
            _process?.Dispose();
            _job?.Dispose();
        }
    }
}
