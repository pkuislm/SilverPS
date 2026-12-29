namespace SilverPalace.Game.World;

internal sealed class SessionCleanup(WorldSessions sessions) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            sessions.Expire(TimeSpan.FromMinutes(15));
    }
}
