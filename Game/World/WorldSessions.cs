using System;
using System.Collections.Generic;
using System.Linq;

namespace SilverPalace.Game.World;

public sealed record WorldView(
    long PlayerId, Guid SessionId, long Sequence,
    double X, double Y, double Z, DateTimeOffset LastSeen);

public sealed class WorldSessions(TimeProvider clock)
{
    // Registration and snapshot traversal share a lock.
    private readonly object _gate = new();
    private readonly Dictionary<long, WorldView> _players = new();

    public int Count { get { lock (_gate) return _players.Count; } }

    public WorldView Join(long playerId)
    {
        ValidatePlayer(playerId);
        lock (_gate)
        {
            var view = new WorldView(playerId, Guid.NewGuid(), 0, 0, 0, 0, clock.GetUtcNow());
            _players[playerId] = view;
            return view;
        }
    }

    public WorldView Move(long playerId, Guid sessionId, long sequence, double x, double y, double z)
    {
        ValidatePlayer(playerId);
        lock (_gate)
        {
            if (!_players.TryGetValue(playerId, out var current) || current.SessionId != sessionId)
                throw new RuleViolation("stale_session");
            if (sequence <= current.Sequence)
                throw new RuleViolation("stale_sequence");
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                throw new RuleViolation("invalid_position");

            var next = current with { Sequence = sequence, X = x, Y = y, Z = z, LastSeen = clock.GetUtcNow() };
            _players[playerId] = next;
            return next;
        }
    }

    public void Touch(long playerId, Guid sessionId)
    {
        if (!TryTouch(playerId, sessionId))
            throw new RuleViolation("stale_session");
    }

    public bool TryTouch(long playerId, Guid sessionId)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(playerId, out var current) || current.SessionId != sessionId)
                return false;
            _players[playerId] = current with { LastSeen = clock.GetUtcNow() };
            return true;
        }
    }

    public bool Leave(long playerId, Guid sessionId)
    {
        ValidatePlayer(playerId);
        lock (_gate)
        {
            return _players.TryGetValue(playerId, out var current)
                && current.SessionId == sessionId && _players.Remove(playerId);
        }
    }

    public WorldView[] Snapshot()
    {
        lock (_gate)
            return _players.Values.ToArray();
    }

    public int Expire(TimeSpan idle)
    {
        if (idle < TimeSpan.Zero)
            throw new RuleViolation("invalid_idle");

        lock (_gate)
        {
            var now = clock.GetUtcNow();
            var expired = 0;
            foreach (var view in _players.Values)
            {
                if (now - view.LastSeen < idle) continue;
                _players.Remove(view.PlayerId);
                expired++;
            }
            return expired;
        }
    }

    private static void ValidatePlayer(long playerId)
    {
        if (playerId <= 0)
            throw new RuleViolation("invalid_player_id");
    }
}
