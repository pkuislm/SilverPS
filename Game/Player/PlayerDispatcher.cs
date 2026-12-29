using System.Threading.Channels;

namespace SilverPalace.Game.Player;

// Adapted from AP's Database/DatabaseWriteQueue.cs and Player.cs. Bound both
// admission and worker count. Only acknowledge a command after it has finished.
public sealed class PlayerDispatcher : IAsyncDisposable
{
    private readonly Channel<Action>[] _queues;
    private readonly Task[] _workers;
    private int _closing;

    public PlayerDispatcher(int partitions = 8, int capacity = 128)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        var options = new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        };
        _queues = Enumerable.Range(0, partitions).Select(_ => Channel.CreateBounded<Action>(options)).ToArray();
        _workers = _queues.Select(queue => Task.Run(async () =>
        {
            await foreach (var work in queue.Reader.ReadAllAsync())
                work();
        })).ToArray();
    }

    // Once admitted, a write survives cancellation of the caller's HTTP request.
    // Retrying the same operation ID returns the committed receipt.
    public Task<T> Run<T>(long playerId, Func<T> work)
    {
        if (playerId <= 0) throw new RuleViolation("invalid_player");
        if (Volatile.Read(ref _closing) != 0) throw new RuleViolation("stopping");
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executionContext = ExecutionContext.Capture();
        if (!_queues[playerId % _queues.Length].Writer.TryWrite(() =>
        {
            try
            {
                if (executionContext != null)
                {
                    ExecutionContext.Run(executionContext, static state =>
                    {
                        var (fn, tcs) = ((Func<T>, TaskCompletionSource<T>))state!;
                        try { tcs.SetResult(fn()); }
                        catch (Exception ex) { tcs.SetException(ex); }
                    }, (work, done));
                }
                else
                {
                    done.SetResult(work());
                }
            }
            catch (Exception error) { done.SetException(error); }
        }))
            throw new RuleViolation("busy");
        return done.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0)
            foreach (var queue in _queues) queue.Writer.TryComplete();
        await Task.WhenAll(_workers);
    }
}
