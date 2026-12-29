namespace SilverPalace.Database;

internal sealed class DatabaseMonitor(MongoRuntime mongo) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!mongo.IsLocal) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            if (mongo.HasExited) throw new InvalidOperationException("Local mongod exited. Check run/mongod.log.");
    }
}
