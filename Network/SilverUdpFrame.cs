using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SilverPalace.Network;

internal enum UdpFrameType : byte
{
    Data = 1,
    Heartbeat = 2,
    HeartbeatAck = 3
}

/// <summary>
/// Authenticated AES-256-GCM cipher for silver-gate-v1/udp datagrams.
/// Wire layout: connId[8 BE] || counter[8 LE] || zero[4] || ciphertext(msgType[1] || body) || tag[16].
/// </summary>
internal sealed class SilverUdpCipher(ulong connectionId, ReadOnlySpan<byte> key) : IDisposable
{
    public const int HeaderSize = 8;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int MinPlaintextSize = 1;
    public const int Overhead = HeaderSize + NonceSize + TagSize; // 36 bytes before plaintext
    public const int MinDatagramSize = Overhead + MinPlaintextSize; // 37 bytes
    public const int HeartbeatBodySize = 16;
    private const int ReplayWindowBits = 64;

    private readonly object _gate = new();
    private readonly AesGcm _aes = new(key, TagSize);
    private ulong _txSequence;
    private bool _rxInitialized;
    private ulong _rxHighWater;
    private ulong _rxWindow;
    private bool _disposed;

    public ulong ConnectionId => connectionId;

    public byte[] Encrypt(UdpFrameType type, ReadOnlySpan<byte> body)
    {
        if (type == 0)
            throw new ArgumentOutOfRangeException(nameof(type), "UDP message type must be nonzero.");
        if (body.Length > SilverFrame.MaxMessageSize)
            throw new ArgumentException($"UDP payload exceeds {SilverFrame.MaxMessageSize} bytes.", nameof(body));

        var plainLen = 1 + body.Length;
        var datagram = new byte[Overhead + plainLen];
        BinaryPrimitives.WriteUInt64BigEndian(datagram.AsSpan(0, HeaderSize), connectionId);

        byte[]? rented = null;
        Span<byte> plain = plainLen <= 256
            ? stackalloc byte[plainLen]
            : (rented = ArrayPool<byte>.Shared.Rent(plainLen)).AsSpan(0, plainLen);
        try
        {
            plain[0] = (byte)type;
            if (!body.IsEmpty)
                body.CopyTo(plain[1..]);

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                BinaryPrimitives.WriteUInt64LittleEndian(datagram.AsSpan(HeaderSize, 8), _txSequence);
                // Bytes [16..20) remain zero in the freshly allocated array.
                _aes.Encrypt(
                    datagram.AsSpan(HeaderSize, NonceSize),
                    plain,
                    datagram.AsSpan(HeaderSize + NonceSize, plainLen),
                    datagram.AsSpan(HeaderSize + NonceSize + plainLen, TagSize),
                    datagram.AsSpan(0, HeaderSize));
                _txSequence = checked(_txSequence + 1);
            }
            return datagram;
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    public bool TryDecrypt(ReadOnlySpan<byte> datagram, out UdpFrameType type, out byte[] body)
    {
        type = default;
        body = [];

        if (datagram.Length is < MinDatagramSize or > MinDatagramSize + SilverFrame.MaxMessageSize)
            return false;
        if (BinaryPrimitives.ReadUInt64BigEndian(datagram[..HeaderSize]) != connectionId)
            return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(HeaderSize + 8, 4)) != 0)
            return false;

        var counter = BinaryPrimitives.ReadUInt64LittleEndian(datagram.Slice(HeaderSize, 8));
        var plainLen = datagram.Length - Overhead;

        byte[]? rented = null;
        Span<byte> plain = plainLen <= 256
            ? stackalloc byte[plainLen]
            : (rented = ArrayPool<byte>.Shared.Rent(plainLen)).AsSpan(0, plainLen);
        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return false;

                if (_rxInitialized)
                {
                    if (counter == _rxHighWater)
                        return false;
                    if (counter < _rxHighWater)
                    {
                        var diff = _rxHighWater - counter;
                        if (diff >= ReplayWindowBits || ((_rxWindow >> (int)diff) & 1UL) != 0)
                            return false;
                    }
                }

                try
                {
                    _aes.Decrypt(
                        datagram.Slice(HeaderSize, NonceSize),
                        datagram.Slice(HeaderSize + NonceSize, plainLen),
                        datagram[^TagSize..],
                        plain,
                        datagram[..HeaderSize]);
                }
                catch (CryptographicException)
                {
                    return false;
                }

                if (plain[0] == 0)
                    return false;

                // Advance anti-replay window only after authentication and header validation succeed.
                if (!_rxInitialized)
                {
                    _rxInitialized = true;
                    _rxHighWater = counter;
                    _rxWindow = 1UL;
                }
                else if (counter > _rxHighWater)
                {
                    var shift = counter - _rxHighWater;
                    _rxWindow = shift < ReplayWindowBits ? ((_rxWindow << (int)shift) | 1UL) : 1UL;
                    _rxHighWater = counter;
                }
                else
                {
                    _rxWindow |= 1UL << (int)(_rxHighWater - counter);
                }

                type = (UdpFrameType)plain[0];
                body = plainLen == 1 ? [] : plain[1..].ToArray();
                return true;
            }
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _aes.Dispose();
        }
    }
}
