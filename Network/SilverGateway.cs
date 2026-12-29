using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SilverPalace.Logging;

namespace SilverPalace.Network;

public sealed class SilverGateway(int port, CommandRouter router, ILogger<SilverGateway> logger,
    TimeProvider? clock = null, ConnectionRegistry? registry = null) : BackgroundService
{
    private const int MaxConnections = 128;
    private readonly TcpListener _listener = new(IPAddress.Loopback, port);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var clients = new List<Task>(MaxConnections);
        ulong nextId = 0;
        _listener.Start();
        logger.LogInformation("SilverNet TCP listening on 127.0.0.1:{Port}", Port);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (clients.Count == MaxConnections) await Task.WhenAny(clients);
                clients.RemoveAll(task => task.IsCompleted);
                TcpClient socket;
                try { socket = await _listener.AcceptTcpClientAsync(stoppingToken); }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                {
                    continue; // The peer left before accept completed.
                }
                clients.Add(ServeAsync(socket, ++nextId, lifetime.Token));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            _listener.Stop();
            await lifetime.CancelAsync();
            await Task.WhenAll(clients);
        }
    }

    private async Task ServeAsync(TcpClient socket, ulong id, CancellationToken token)
    {
        using var connection = socket;
        string remote = "unknown";
        try { remote = socket.Client.RemoteEndPoint?.ToString() ?? "unknown"; } catch { }
        ActiveConnection? entry = null;
        try
        {
            using var peer = await SilverConnection.AcceptAsync(connection, id, _clock, token);
            using var session = router.Open(peer.ConnectionId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            entry = registry?.Register(peer.ConnectionId, remote, session,
                _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                () => { try { peer.Dispose(); } catch { } },
                (pkg, ct) => peer.SendAsync(pkg, ct));
            while (!token.IsCancellationRequested)
            {
                var request = await peer.ReceiveAsync(timeout, TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(10), session.TryTouch);
                var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                entry?.Touch(nowMs);
                var reqCmd = request.Head.Cmd;
                SpLogger.Packet(true, reqCmd, router.CommandName(reqCmd), request.Body.Span,
                    peer.ConnectionId, session.RoleId);
                var responses = await router.DispatchAsync(session, request);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                foreach (var response in responses)
                {
                    await peer.SendAsync(response, timeout.Token);
                    var rspCmd = response.Head.Cmd;
                    SpLogger.Packet(false, rspCmd, router.CommandName(rspCmd), response.Body.Span,
                        peer.ConnectionId, session.RoleId);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or CryptographicException or ObjectDisposedException)
        {
            logger.LogDebug("SilverNet connection {Id} closed: {Reason}", id, e.Message);
        }
        catch (Exception e)
        {
            logger.LogError(e, "SilverNet connection {Id} failed", id);
        }
        finally
        {
            if (entry != null) registry?.Unregister(entry.ConnectionId);
        }
    }
}
