using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Google.Protobuf;
using Pb.Network;
using SilverPalace.Game.Login;
using SilverPalace.Logging;

namespace SilverPalace.Network;

public sealed class SilverGateway(int port, CommandRouter router, ILogger<SilverGateway> logger,
    TimeProvider? clock = null, ConnectionRegistry? registry = null,
    IPAddress? bindAddress = null, bool enableUdp = true, int? udpPort = null) : BackgroundService
{
    private sealed class UdpPeerEntry(SilverConnection peer, LoginSession session)
    {
        public SilverConnection Peer { get; } = peer;
        public LoginSession Session { get; } = session;
        public ActiveConnection? RegistryEntry { get; set; }
        public EndPoint? LastRemoteEndPoint { get; set; }
    }

    private const int MaxConnections = 128;
    private readonly IPAddress _bindAddress = bindAddress ?? IPAddress.Loopback;
    private readonly TcpListener _listener = new(bindAddress ?? IPAddress.Loopback, port);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<ulong, UdpPeerEntry> _udpPeers = new();
    private Socket? _udpSocket;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int UdpPort => _udpSocket?.LocalEndPoint is IPEndPoint ep ? ep.Port : 0;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var clients = new List<Task>(MaxConnections);
        ulong nextId = 0;
        _listener.Start();
        if (enableUdp)
            _udpSocket = BindUdpSocket();

        logger.LogInformation("SilverNet TCP listening on {Host}:{Port}, UDP {UdpStatus}",
            _bindAddress, Port,
            UdpPort > 0 ? $"listening on {_bindAddress}:{UdpPort}" : "disabled");

        var udpLoop = _udpSocket is { } udp ? PumpUdpAsync(udp, lifetime.Token) : Task.CompletedTask;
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
            _udpSocket?.Dispose();
            _udpSocket = null;
            await Task.WhenAll(clients);
            await udpLoop;
        }
    }

    private Socket BindUdpSocket()
    {
        var socket = new Socket(_bindAddress.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        SilverConnection.DisableUdpConnReset(socket);
        try
        {
            if (udpPort is int explicitPort)
            {
                socket.Bind(new IPEndPoint(_bindAddress, explicitPort));
                return socket;
            }
            if (port != 0)
            {
                socket.Bind(new IPEndPoint(_bindAddress, Port));
                return socket;
            }
            try
            {
                socket.Bind(new IPEndPoint(_bindAddress, Port));
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                socket.Bind(new IPEndPoint(_bindAddress, 0));
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task PumpUdpAsync(Socket udpSocket, CancellationToken token)
    {
        var buffer = new byte[65536];
        EndPoint anyRemote = new IPEndPoint(
            _bindAddress.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);

        while (!token.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try
            {
                received = await udpSocket.ReceiveFromAsync(buffer, SocketFlags.None, anyRemote, token);
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset
                or SocketError.ConnectionAborted or SocketError.MessageSize or SocketError.Interrupted)
            {
                continue;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }

            if (received.ReceivedBytes < SilverUdpCipher.MinDatagramSize)
                continue;

            var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            if (!TryHandleUdpDatagram(buffer, received.ReceivedBytes, received.RemoteEndPoint, nowMs,
                    out var entry, out var udpType, out var body, out var ackDatagram))
                continue;

            if (udpType == UdpFrameType.Heartbeat)
            {
                if (ackDatagram is null)
                    continue;
                try
                {
                    await udpSocket.SendToAsync(ackDatagram, SocketFlags.None, received.RemoteEndPoint, token);
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { break; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                continue;
            }

            if (udpType != UdpFrameType.Data)
                continue;

            CSMsgPkg request;
            try
            {
                request = CSMsgPkg.Parser.ParseFrom(body);
            }
            catch (InvalidProtocolBufferException)
            {
                continue;
            }
            if (request.Head is not { Cmd: > 0 })
                continue;

            try
            {
                await DispatchUdpPacketAsync(udpSocket, entry, request, received.RemoteEndPoint, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or SocketException or InvalidDataException
                or CryptographicException or ObjectDisposedException)
            {
                logger.LogDebug("SilverNet UDP packet for connection {Id} ignored: {Reason}", entry.Peer.ConnectionId, e.Message);
            }
            catch (Exception e)
            {
                logger.LogError(e, "SilverNet UDP packet for connection {Id} failed", entry.Peer.ConnectionId);
            }
        }
    }

    private bool TryHandleUdpDatagram(byte[] buffer, int length, EndPoint remoteEndPoint, long nowMs,
        out UdpPeerEntry entry, out UdpFrameType udpType, out byte[] body, out byte[]? ackDatagram)
    {
        entry = null!;
        udpType = default;
        body = [];
        ackDatagram = null;

        var datagram = buffer.AsSpan(0, length);
        var connId = BinaryPrimitives.ReadUInt64BigEndian(datagram[..SilverUdpCipher.HeaderSize]);
        if (!_udpPeers.TryGetValue(connId, out var found))
            return false;
        if (!found.Peer.TryDecryptUdp(datagram, out udpType, out body))
            return false;

        entry = found;
        entry.LastRemoteEndPoint = remoteEndPoint;
        entry.RegistryEntry?.Touch(nowMs);
        entry.Session.TryTouch();

        if (udpType == UdpFrameType.Heartbeat)
        {
            if (body.Length != SilverUdpCipher.HeartbeatBodySize)
                return false;
            Span<byte> ack = stackalloc byte[SilverUdpCipher.HeartbeatBodySize];
            body.AsSpan(0, 8).CopyTo(ack[..8]);
            BinaryPrimitives.WriteUInt64BigEndian(ack[8..], (ulong)Math.Max(0L, nowMs));
            ackDatagram = entry.Peer.EncryptUdp(UdpFrameType.HeartbeatAck, ack);
        }
        return true;
    }

    private async Task DispatchUdpPacketAsync(Socket udpSocket, UdpPeerEntry entry, CSMsgPkg request,
        EndPoint remoteEndPoint, CancellationToken token)
    {
        var reqCmd = request.Head.Cmd;
        SpLogger.Packet(true, reqCmd, router.CommandName(reqCmd), request.Body.Span,
            entry.Peer.ConnectionId, entry.Session.RoleId, "SilverGateway.UDP");
        var responses = await router.DispatchAsync(entry.Session, request);
        foreach (var response in responses)
        {
            var rspCmd = response.Head.Cmd;
            if (router.IsUdpCommand(rspCmd))
            {
                var datagram = entry.Peer.EncryptUdp(UdpFrameType.Data, response.ToByteArray());
                await udpSocket.SendToAsync(datagram, SocketFlags.None, remoteEndPoint, token);
                SpLogger.Packet(false, rspCmd, router.CommandName(rspCmd), response.Body.Span,
                    entry.Peer.ConnectionId, entry.Session.RoleId, "SilverGateway.UDP");
            }
            else
            {
                await entry.Peer.SendAsync(response, token);
                SpLogger.Packet(false, rspCmd, router.CommandName(rspCmd), response.Body.Span,
                    entry.Peer.ConnectionId, entry.Session.RoleId);
            }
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
            var advertisedUdpPort = checked((ushort)UdpPort);
            using var peer = await SilverConnection.AcceptAsync(connection, id, advertisedUdpPort, _clock, token);
            using var session = router.Open(peer.ConnectionId);
            var udpEntry = new UdpPeerEntry(peer, session);
            _udpPeers[peer.ConnectionId] = udpEntry;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                entry = registry?.Register(peer.ConnectionId, remote, session,
                    _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                    () => { try { peer.Dispose(); } catch { } },
                    (pkg, ct) => peer.SendAsync(pkg, ct));
                udpEntry.RegistryEntry = entry;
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
            finally
            {
                _udpPeers.TryRemove(peer.ConnectionId, out _);
                try { await router.FlushDisconnectAsync(session); } catch { }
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
