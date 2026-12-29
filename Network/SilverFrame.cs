using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SilverPalace.Network;

internal enum FrameType : byte
{
    ClientHello = 1, ServerHello, ClientFinished, ServerFinished, Data, Heartbeat
}

internal sealed class SilverFrame
{
    public const int MaxMessageSize = 1024 * 1024;
    public const int Overhead = 12 + 16; // GCM nonce and tag
    public const int ClientFinishedSize = 17;
    public const int ServerFinishedSize = 20;
    public const int HeartbeatAckSize = 12;
    private const int HeaderSize = 5;
    private readonly byte[] _bytes;

    public FrameType Type => (FrameType)_bytes[0];
    public ReadOnlySpan<byte> Header => _bytes.AsSpan(0, HeaderSize);
    public Span<byte> Payload => _bytes.AsSpan(HeaderSize);

    public SilverFrame(FrameType type, int size)
    {
        _bytes = new byte[HeaderSize + size];
        _bytes[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(_bytes.AsSpan(1), size);
    }

    public ValueTask WriteAsync(Stream stream, CancellationToken token) => stream.WriteAsync(_bytes, token);

    public static async Task<SilverFrame> ReadAsync(Stream stream, FrameType expected, CancellationToken token)
    {
        var header = new byte[HeaderSize];
        await stream.ReadExactlyAsync(header, token);
        var type = (FrameType)header[0];
        var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        // Validate both the handshake phase and the size before allocating the payload.
        var valid = type switch
        {
            FrameType.ClientHello => size == 34,
            FrameType.ServerHello => size == 48,
            FrameType.ClientFinished => size == Overhead + ClientFinishedSize,
            FrameType.ServerFinished => size == Overhead + ServerFinishedSize,
            FrameType.Data => size is > Overhead and <= Overhead + MaxMessageSize,
            FrameType.Heartbeat => expected == FrameType.Data && size is Overhead or (Overhead + HeartbeatAckSize),
            _ => false
        };
        if (!valid || (type != expected && type != FrameType.Heartbeat))
            throw new InvalidDataException($"Expected {expected}, received {type} with length {size}.");

        var frame = new SilverFrame(type, (int)size);
        await stream.ReadExactlyAsync(frame._bytes.AsMemory(HeaderSize), token);
        return frame;
    }
}

// Each direction has its own key and sequence. Finished consumes zero; every subsequent encrypted frame (Data or Heartbeat) advances the sequence.
internal sealed class SilverCipher(ReadOnlySpan<byte> key) : IDisposable
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly AesGcm _aes = new(key, TagSize);
    private ulong _sequence;

    public SilverFrame Encrypt(FrameType type, ReadOnlySpan<byte> plaintext)
    {
        var frame = new SilverFrame(type, plaintext.Length + SilverFrame.Overhead);
        var payload = frame.Payload;
        // The last four bytes of the nonce are zero in the freshly allocated frame.
        BinaryPrimitives.WriteUInt64LittleEndian(payload, _sequence);
        _aes.Encrypt(payload[..NonceSize], plaintext, payload[NonceSize..^TagSize], payload[^TagSize..], frame.Header);
        _sequence = checked(_sequence + 1);
        return frame;
    }

    public byte[] Decrypt(SilverFrame frame)
    {
        var payload = frame.Payload;
        if (BinaryPrimitives.ReadUInt64LittleEndian(payload) != _sequence ||
            BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]) != 0)
            throw new InvalidDataException("Unexpected SilverNet nonce.");

        var plaintextLen = payload.Length - SilverFrame.Overhead;
        var plaintext = plaintextLen == 0 ? [] : new byte[plaintextLen];
        _aes.Decrypt(payload[..NonceSize], payload[NonceSize..^TagSize], payload[^TagSize..], plaintext, frame.Header);
        _sequence = checked(_sequence + 1);
        return plaintext;
    }

    public void Dispose() => _aes.Dispose();
}
