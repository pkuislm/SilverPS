namespace SilverPalace.Admin;

public sealed record AdminLogEntry(long Id, DateTimeOffset Time, string Level, string Source, string Message);

public static class AdminLog
{
    public const int Capacity = 1000;
    private static readonly object Gate = new();
    private static readonly Queue<AdminLogEntry> Entries = new();
    private static long _sequence;

    public static void Add(string level, string source, string message)
    {
        var trimmed = message.Length > 8000 ? message[..8000] + "…" : message;
        lock (Gate)
        {
            Entries.Enqueue(new AdminLogEntry(++_sequence, DateTimeOffset.Now, level, source, trimmed));
            while (Entries.Count > Capacity)
                Entries.Dequeue();
        }
    }

    public static AdminLogEntry[] Since(long after, int limit = 300)
    {
        lock (Gate)
            return Entries.Where(e => e.Id > after).TakeLast(Math.Clamp(limit, 1, Capacity)).ToArray();
    }

    public static AdminLogEntry[] RecentErrors(int count = 20)
    {
        lock (Gate)
            return Entries.Where(e => e.Level == "ERROR").TakeLast(Math.Clamp(count, 1, 200)).Reverse().ToArray();
    }

    public static AdminLogEntry[] Snapshot(int limit = Capacity)
    {
        lock (Gate)
            return Entries.TakeLast(Math.Clamp(limit, 1, Capacity)).ToArray();
    }
}
