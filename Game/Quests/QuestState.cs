using Pb.Network;

namespace SilverPalace.Game.Quests;

public readonly record struct QuestKey(uint Type, uint Id)
{
    public TaskIdType ToMessage() => new() { TaskId = Id, TaskType = Type };
    public static QuestKey From(TaskIdType? task) => task == null ? default : new(task.TaskType, task.TaskId);
}

public sealed class QuestProgress
{
    public QuestKey Key { get; set; }
    public ulong Step { get; set; }
    public bool Activated { get; set; }
    public Dictionary<ulong, uint> Actions { get; set; } = [];
    public Dictionary<uint, long> Variables { get; set; } = [];
    public Dictionary<ulong, Dictionary<uint, long>> Checkpoints { get; set; } = [];
}

public sealed class QuestState
{
    public Dictionary<uint, CaseProgress> Cases { get; set; } = [];
    public List<QuestProgress> Active { get; set; } = [];
    public HashSet<QuestKey> Finished { get; set; } = [];
    public HashSet<uint> Conditions { get; set; } = [];
    public Dictionary<ulong, QuestKey> Tracked { get; set; } = [];
    // Keep item side effects idempotent across retries, resets and failure branches.
    public Dictionary<uint, HashSet<ulong>> SettledActions { get; set; } = [];
}

public sealed class QuestSession
{
    internal Dictionary<QuestKey, Dictionary<uint, long>> Variables { get; } = [];
}
