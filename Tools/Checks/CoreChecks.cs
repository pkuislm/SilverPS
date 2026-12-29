using SilverPalace.Game;
using SilverPalace.Game.Player;
using SilverPalace.Game.World;

internal static class CoreChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (RuleViolation error) when (error.Code == code) { return; }
        throw new InvalidOperationException($"Expected {code}");
    }

    public static async Task Run()
    {
        var clock = new Clock();
        var world = new WorldSessions(clock);
        var old = world.Join(1);
        var session = world.Join(1).SessionId;
        Check(!world.Leave(1, old.SessionId), "Old leave removed the replacement session");
        Reject("stale_session", () => world.Move(1, old.SessionId, 1, 0, 0, 0));
        clock.Now = clock.Now.AddSeconds(4);
        var moved = world.Move(1, session, 2, 1, 2, 3);
        clock.Now = clock.Now.AddSeconds(4);
        Reject("stale_sequence", () => world.Move(1, session, 1, 9, 9, 9));
        Reject("stale_sequence", () => world.Move(1, session, 2, 9, 9, 9));
        var idle = TimeSpan.FromSeconds(5);
        Check(world.Expire(idle) == 0 && world.Snapshot().Single() == moved, "Unexpected position or expiry");
        clock.Now = clock.Now.AddSeconds(1);
        Check(world.Expire(idle) == 1 && world.Snapshot().Length == 0, "Session did not expire at idle limit");
        Reject("stale_session", () => world.Move(1, session, 3, 0, 0, 0));

        var timeout = TimeSpan.FromSeconds(10);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new PlayerDispatcher(partitions: 2, capacity: 2);
        Task? closing = null;
        var order = 0;
        try
        {
            var first = dispatcher.Run(1, () =>
            {
                entered.SetResult();
                release.Task.WaitAsync(timeout).GetAwaiter().GetResult();
                return Interlocked.Increment(ref order);
            });
            await entered.Task.WaitAsync(timeout);
            var failure = dispatcher.Run<int>(1, () =>
            {
                Check(Interlocked.Increment(ref order) == 2, "Second operation ran out of order");
                throw new RuleViolation("test_failure");
            });
            var last = dispatcher.Run(1, () => Interlocked.Increment(ref order));
            Reject("busy", () => dispatcher.Run(1, () => 0));
            Check(await dispatcher.Run(2, () => 42).WaitAsync(timeout) == 42, "Other partition stalled");
            closing = dispatcher.DisposeAsync().AsTask();
            Check(!closing.IsCompleted, "Shutdown skipped pending operations");
            Reject("stopping", () => dispatcher.Run(2, () => 0));
            release.SetResult();
            await closing.WaitAsync(timeout);
            Check(first.IsCompletedSuccessfully && first.Result == 1 && last.IsCompletedSuccessfully && last.Result == 3,
                "Shutdown failed to drain the player queue in order");
            Reject("test_failure", () => failure.WaitAsync(timeout).GetAwaiter().GetResult());
        }
        finally
        {
            release.TrySetResult();
            await (closing ?? dispatcher.DisposeAsync().AsTask()).WaitAsync(timeout);
        }
    }
}
