using System.Collections.Concurrent;
using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Login;
using SilverPalace.Logging;
using Cmd = Pb.Network.EClientServerCmds;

namespace SilverPalace.Network;

public sealed class ActiveConnection
{
    private readonly Action _close;
    private readonly Func<CSMsgPkg, CancellationToken, Task>? _send;
    private long _lastActiveMs;

    public ulong ConnectionId { get; }
    public string RemoteEndPoint { get; }
    public long ConnectedAtMs { get; }
    public long LastActiveAtMs => Volatile.Read(ref _lastActiveMs);
    public LoginSession Session { get; }

    internal ActiveConnection(ulong connectionId, string remoteEndPoint, LoginSession session,
        long connectedAtMs, Action close, Func<CSMsgPkg, CancellationToken, Task>? send = null)
    {
        ConnectionId = connectionId;
        RemoteEndPoint = remoteEndPoint;
        Session = session;
        ConnectedAtMs = connectedAtMs;
        _lastActiveMs = connectedAtMs;
        _close = close;
        _send = send;
    }

    internal void Touch(long nowMs) => Volatile.Write(ref _lastActiveMs, nowMs);
    public void Kick() => _close();

    public async Task<bool> TrySendPushAsync(Cmd cmd, IMessage body, string cmdName, CancellationToken ct = default)
    {
        if (_send is null) return false;
        var head = new CSMsgHead { Version = 1, Cmd = (uint)cmd };
#pragma warning disable CS0612 // GameId is required by older clients on server push envelopes.
        head.GameId = 1;
#pragma warning restore CS0612
        var pkg = new CSMsgPkg { Head = head, Body = body.ToByteString() };
        try
        {
            await _send(pkg, ct);
            SpLogger.Packet(false, (uint)cmd, cmdName, pkg.Body.Span, ConnectionId, Session.RoleId);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class ConnectionRegistry
{
    private readonly ConcurrentDictionary<ulong, ActiveConnection> _connections = new();

    public int Count => _connections.Count;

    public ActiveConnection Register(ulong connectionId, string remoteEndPoint, LoginSession session,
        long nowMs, Action close, Func<CSMsgPkg, CancellationToken, Task>? send = null)
    {
        var info = new ActiveConnection(connectionId, remoteEndPoint, session, nowMs, close, send);
        _connections[connectionId] = info;
        return info;
    }

    public void Unregister(ulong connectionId) => _connections.TryRemove(connectionId, out _);

    public ActiveConnection[] Snapshot() =>
        _connections.Values.OrderBy(static c => c.ConnectionId).ToArray();

    public ActiveConnection? FindByRole(long roleId) =>
        _connections.Values.FirstOrDefault(c => c.Session.RoleId == roleId || c.Session.Player?.Id == roleId);

    public int KickRole(long roleId)
    {
        var kicked = 0;
        foreach (var conn in _connections.Values)
        {
            if (conn.Session.RoleId == roleId || conn.Session.Player?.Id == roleId)
            {
                conn.Kick();
                kicked++;
            }
        }
        return kicked;
    }

    public int KickAccount(string account)
    {
        var kicked = 0;
        foreach (var conn in _connections.Values)
        {
            if (string.Equals(conn.Session.Account, account, StringComparison.OrdinalIgnoreCase))
            {
                conn.Kick();
                kicked++;
            }
        }
        return kicked;
    }

    public int KickAll()
    {
        var snapshot = _connections.Values.ToArray();
        foreach (var conn in snapshot) conn.Kick();
        return snapshot.Length;
    }
}
