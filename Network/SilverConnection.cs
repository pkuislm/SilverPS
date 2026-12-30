using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Google.Protobuf;
using Pb.Network;

namespace SilverPalace.Network;

/// <summary>A connected SilverNet peer. Reads and writes can run concurrently.</summary>
public sealed class SilverConnection : IDisposable
{
    private readonly TcpClient _socket;
    private readonly NetworkStream _stream;
    private readonly SilverSession _session;
    private readonly bool _isServer;
    private readonly TimeProvider _clock;
    private readonly IPEndPoint? _udpRemoteEndPoint;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly SemaphoreSlim _receive = new(1, 1);
    private Socket? _udpSocket;
    private long _lastServerTimeMs;
    private uint _lastServerRttUs;
    private bool _disposed;

    public ulong ConnectionId => _session.Id;
    public ushort UdpPort => _session.UdpPort;
    public long LastServerTimeMs => Volatile.Read(ref _lastServerTimeMs);
    public uint LastServerRttUs => Volatile.Read(ref _lastServerRttUs);

    private SilverConnection(TcpClient socket, SilverSession session, bool isServer, TimeProvider clock,
        IPEndPoint? udpRemoteEndPoint = null)
    {
        _socket = socket;
        _stream = socket.GetStream();
        _session = session;
        _isServer = isServer;
        _clock = clock;
        _udpRemoteEndPoint = udpRemoteEndPoint;
    }

    internal static void DisableUdpConnReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            const int SioUdpConnReset = -1744830452; // 0x9800000C
            socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        }
        catch (SocketException) { }
        catch (PlatformNotSupportedException) { }
    }

    public static async Task<SilverConnection> ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        using var timeout = HandshakeTimeout(cancellationToken);
        var socket = new TcpClient { NoDelay = true };
        try
        {
            await socket.ConnectAsync(host, port, timeout.Token);
            var session = await SilverSession.ConnectAsync(socket.GetStream(), timeout.Token);
            IPEndPoint? udpRemote = session.UdpPort > 0 && socket.Client.RemoteEndPoint is IPEndPoint tcpEp
                ? new IPEndPoint(tcpEp.Address.IsIPv4MappedToIPv6 ? tcpEp.Address.MapToIPv4() : tcpEp.Address, session.UdpPort)
                : null;
            return new SilverConnection(socket, session, isServer: false, TimeProvider.System, udpRemote);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static async Task<SilverConnection> AcceptAsync(TcpClient socket, ulong id, ushort udpPort,
        TimeProvider clock, CancellationToken token)
    {
        using var timeout = HandshakeTimeout(token);
        socket.NoDelay = true;
        var session = await SilverSession.AcceptAsync(socket.GetStream(), id, udpPort, timeout.Token);
        return new SilverConnection(socket, session, isServer: true, clock);
    }

    private static CancellationTokenSource HandshakeTimeout(CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return timeout;
    }

    public async Task SendAsync(CSMsgPkg packet, CancellationToken cancellationToken = default)
    {
        if (packet.Head is not { Cmd: > 0 } || packet.CalculateSize() > SilverFrame.MaxMessageSize)
            throw new ArgumentException("Expected a nonzero command and a packet of at most 1 MiB.", nameof(packet));

        await _send.WaitAsync(cancellationToken);
        try
        {
            var plaintext = packet.ToByteArray();
            SilverFrame frame;
            lock (_session)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                frame = _session.Tx.Encrypt(FrameType.Data, plaintext);
            }
            await frame.WriteAsync(_stream, cancellationToken);
        }
        catch
        {
            // A cancelled or partial write can no longer be retried with the same sequence.
            Dispose();
            throw;
        }
        finally { _send.Release(); }
    }

    public async Task SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        if (_isServer)
            throw new InvalidOperationException("Only SilverNet clients initiate heartbeats.");

        await _send.WaitAsync(cancellationToken);
        try
        {
            SilverFrame frame;
            lock (_session)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                frame = _session.Tx.Encrypt(FrameType.Heartbeat, ReadOnlySpan<byte>.Empty);
            }
            await frame.WriteAsync(_stream, cancellationToken);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { _send.Release(); }
    }

    private SilverFrame EncryptHeartbeatAck()
    {
        Span<byte> ack = stackalloc byte[SilverFrame.HeartbeatAckSize];
        var nowMs = Math.Max(0L, _clock.GetUtcNow().ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteUInt64BigEndian(ack, (ulong)nowMs);
        BinaryPrimitives.WriteUInt32BigEndian(ack[8..], 0u);
        lock (_session)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _session.Tx.Encrypt(FrameType.Heartbeat, ack);
        }
    }

    private async Task WriteHeartbeatAckAsync(CancellationToken token)
    {
        await _send.WaitAsync(token);
        try
        {
            var frame = EncryptHeartbeatAck();
            await frame.WriteAsync(_stream, token);
        }
        finally { _send.Release(); }
    }

    public Task<CSMsgPkg> ReceiveAsync(CancellationToken cancellationToken = default) =>
        ReceiveCoreAsync(null, default, default, null, cancellationToken);

    internal Task<CSMsgPkg> ReceiveAsync(CancellationTokenSource timeout, TimeSpan readTimeout,
        TimeSpan writeTimeout, Action? onHeartbeat = null) =>
        ReceiveCoreAsync(timeout, readTimeout, writeTimeout, onHeartbeat, timeout.Token);

    private async Task<CSMsgPkg> ReceiveCoreAsync(CancellationTokenSource? timeout, TimeSpan readTimeout,
        TimeSpan writeTimeout, Action? onHeartbeat, CancellationToken cancellationToken)
    {
        timeout?.CancelAfter(readTimeout);
        await _receive.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                timeout?.CancelAfter(readTimeout);
                var frame = await SilverFrame.ReadAsync(_stream, FrameType.Data, cancellationToken);
                byte[] plaintext;
                lock (_session)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    plaintext = _session.Rx.Decrypt(frame);
                }
                if (frame.Type == FrameType.Heartbeat)
                {
                    if (_isServer)
                    {
                        if (plaintext.Length != 0)
                            throw new InvalidDataException("Expected an empty client heartbeat.");
                        timeout?.CancelAfter(writeTimeout);
                        await WriteHeartbeatAckAsync(cancellationToken);
                    }
                    else
                    {
                        if (plaintext.Length != SilverFrame.HeartbeatAckSize)
                            throw new InvalidDataException("Expected a 12-byte server heartbeat acknowledgement.");
                        Volatile.Write(ref _lastServerTimeMs, (long)BinaryPrimitives.ReadUInt64BigEndian(plaintext));
                        Volatile.Write(ref _lastServerRttUs, BinaryPrimitives.ReadUInt32BigEndian(plaintext.AsSpan(8)));
                    }
                    onHeartbeat?.Invoke();
                    continue;
                }
                var packet = CSMsgPkg.Parser.ParseFrom(plaintext);
                if (packet.Head is not { Cmd: > 0 })
                    throw new InvalidDataException("Missing SilverNet command.");
                return packet;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { _receive.Release(); }
    }

    internal bool TryDecryptUdp(ReadOnlySpan<byte> datagram, out UdpFrameType type, out byte[] body) =>
        _session.UdpRx.TryDecrypt(datagram, out type, out body);

    internal byte[] EncryptUdp(UdpFrameType type, ReadOnlySpan<byte> body) =>
        _session.UdpTx.Encrypt(type, body);

    private Socket EnsureClientUdpSocket()
    {
        if (_isServer)
            throw new InvalidOperationException("Only SilverNet clients open a connected UDP socket.");
        if (_udpRemoteEndPoint is null)
            throw new InvalidOperationException("Server did not advertise a UDP port.");

        lock (_session)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_udpSocket is null)
            {
                var udp = new Socket(_udpRemoteEndPoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                DisableUdpConnReset(udp);
                udp.Connect(_udpRemoteEndPoint);
                _udpSocket = udp;
            }
            return _udpSocket;
        }
    }

    public byte[] BuildUdpDatagram(CSMsgPkg packet)
    {
        if (packet.Head is not { Cmd: > 0 } || packet.CalculateSize() > SilverFrame.MaxMessageSize)
            throw new ArgumentException("Expected a nonzero command and a packet of at most 1 MiB.", nameof(packet));
        return _session.UdpTx.Encrypt(UdpFrameType.Data, packet.ToByteArray());
    }

    public async Task SendRawUdpDatagramAsync(byte[] datagram, CancellationToken cancellationToken = default)
    {
        var udp = EnsureClientUdpSocket();
        await udp.SendAsync(datagram, SocketFlags.None, cancellationToken);
    }

    public async Task SendUdpAsync(CSMsgPkg packet, CancellationToken cancellationToken = default)
    {
        var datagram = BuildUdpDatagram(packet);
        await SendRawUdpDatagramAsync(datagram, cancellationToken);
    }

    public async Task SendUdpHeartbeatAsync(ulong clientSentMs, CancellationToken cancellationToken = default)
    {
        var udp = EnsureClientUdpSocket();
        var body = new byte[SilverUdpCipher.HeartbeatBodySize];
        BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(0, 8), clientSentMs);
        var datagram = _session.UdpTx.Encrypt(UdpFrameType.Heartbeat, body);
        await udp.SendAsync(datagram, SocketFlags.None, cancellationToken);
    }

    public async Task<(ulong ClientSentMs, ulong ServerTimeMs)> ReceiveUdpHeartbeatAckAsync(
        CancellationToken cancellationToken = default)
    {
        var udp = EnsureClientUdpSocket();
        var buffer = new byte[65536];
        while (true)
        {
            var len = await udp.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
            if (!_session.UdpRx.TryDecrypt(buffer.AsSpan(0, len), out var type, out var body))
                continue;
            if (type == UdpFrameType.HeartbeatAck && body.Length == SilverUdpCipher.HeartbeatBodySize)
            {
                return (
                    BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(0, 8)),
                    BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(8, 8)));
            }
        }
    }

    public async Task<CSMsgPkg> ReceiveUdpAsync(CancellationToken cancellationToken = default)
    {
        var udp = EnsureClientUdpSocket();
        var buffer = new byte[65536];
        while (true)
        {
            var len = await udp.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
            if (!_session.UdpRx.TryDecrypt(buffer.AsSpan(0, len), out var type, out var body))
                continue;
            if (type == UdpFrameType.Data)
            {
                var packet = CSMsgPkg.Parser.ParseFrom(body);
                if (packet.Head is { Cmd: > 0 })
                    return packet;
            }
        }
    }

    public void Dispose()
    {
        lock (_session)
        {
            if (_disposed) return;
            _disposed = true;
            _udpSocket?.Dispose();
            _udpSocket = null;
            _socket.Dispose();
            _session.Dispose();
        }
    }
}
