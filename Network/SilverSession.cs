using System.Buffers.Binary;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Org.BouncyCastle.Security;

namespace SilverPalace.Network;

internal sealed record SilverSession(
    ulong Id,
    ushort UdpPort,
    SilverCipher Rx,
    SilverCipher Tx,
    SilverUdpCipher UdpRx,
    SilverUdpCipher UdpTx) : IDisposable
{
    private const ushort Version = 1;
    private static readonly byte[] NoToken = new byte[SilverFrame.ClientFinishedSize] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    private static readonly byte[] ServerFinishedOk = new byte[SilverFrame.ServerFinishedSize];

    public static async Task<SilverSession> ConnectAsync(Stream stream, CancellationToken token)
    {
        using var exchange = new KeyExchange();
        var client = new SilverFrame(FrameType.ClientHello, 34);
        BinaryPrimitives.WriteUInt16BigEndian(client.Payload, Version);
        exchange.WritePublicKey(client.Payload[2..]);
        await client.WriteAsync(stream, token);

        var server = await SilverFrame.ReadAsync(stream, FrameType.ServerHello, token);
        var status = BinaryPrimitives.ReadUInt32BigEndian(server.Payload[2..]);
        if (BinaryPrimitives.ReadUInt16BigEndian(server.Payload) != Version || status != 0)
            throw new InvalidDataException($"SilverNet ServerHello rejected (status {status}).");

        var session = exchange.Derive(client.Payload, server.Payload, isServer: false);
        try
        {
            await session.Tx.Encrypt(FrameType.ClientFinished, NoToken).WriteAsync(stream, token);
            var finished = await SilverFrame.ReadAsync(stream, FrameType.ServerFinished, token);
            var finishedPlaintext = session.Rx.Decrypt(finished);
            var finishedStatus = BinaryPrimitives.ReadUInt32BigEndian(finishedPlaintext);
            if (finishedStatus != 0)
                throw new InvalidDataException($"SilverNet ServerFinished rejected (status {finishedStatus}).");
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public static async Task<SilverSession> AcceptAsync(Stream stream, ulong id, ushort udpPort, CancellationToken token)
    {
        var client = await SilverFrame.ReadAsync(stream, FrameType.ClientHello, token);
        if (BinaryPrimitives.ReadUInt16BigEndian(client.Payload) != Version)
            throw new InvalidDataException("Unsupported SilverNet version.");

        using var exchange = new KeyExchange();
        var server = new SilverFrame(FrameType.ServerHello, 48);
        BinaryPrimitives.WriteUInt16BigEndian(server.Payload, Version);
        // status remains zero; udpPort advertises the local UDP gate endpoint (0 disables UDP).
        BinaryPrimitives.WriteUInt64BigEndian(server.Payload[6..], id);
        BinaryPrimitives.WriteUInt16BigEndian(server.Payload[14..], udpPort);
        exchange.WritePublicKey(server.Payload[16..]);

        var session = exchange.Derive(client.Payload, server.Payload, isServer: true);
        try
        {
            await server.WriteAsync(stream, token);
            var finished = await SilverFrame.ReadAsync(stream, FrameType.ClientFinished, token);
            if (!session.Rx.Decrypt(finished).AsSpan().SequenceEqual(NoToken))
                throw new InvalidDataException("Expected a no-token ClientFinished.");
            await session.Tx.Encrypt(FrameType.ServerFinished, ServerFinishedOk).WriteAsync(stream, token);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Rx.Dispose();
        Tx.Dispose();
        UdpRx.Dispose();
        UdpTx.Dispose();
    }

    private sealed class KeyExchange : IDisposable
    {
        private readonly byte[] _private = new byte[X25519.ScalarSize];

        public KeyExchange() => X25519.GeneratePrivateKey(new SecureRandom(), _private);
        public void WritePublicKey(Span<byte> output) => X25519.GeneratePublicKey(_private, output);
        public void Dispose() => CryptographicOperations.ZeroMemory(_private);

        public SilverSession Derive(ReadOnlySpan<byte> client, ReadOnlySpan<byte> server, bool isServer)
        {
            var peer = isServer ? client[2..] : server[16..];
            Span<byte> shared = stackalloc byte[32];
            Span<byte> keys = stackalloc byte[64];
            try
            {
                if (!X25519.CalculateAgreement(_private, peer, shared))
                    throw new CryptographicException("Invalid X25519 peer key.");

                var kx = new Blake2bDigest(512);
                kx.BlockUpdate(shared);
                kx.BlockUpdate(client[2..]);
                kx.BlockUpdate(server[16..]);
                kx.DoFinal(keys);

                Span<byte> transcript = stackalloc byte[32];
                var hash = new Blake2bDigest(256);
                hash.BlockUpdate(client);
                hash.BlockUpdate(server);
                hash.DoFinal(transcript);

                var connId = BinaryPrimitives.ReadUInt64BigEndian(server[6..]);
                var udpPort = BinaryPrimitives.ReadUInt16BigEndian(server[14..]);
                var down = TcpCipher(keys[..32], transcript);
                var up = TcpCipher(keys[32..], transcript);
                var udpDown = UdpCipher(connId, keys[..32], transcript);
                var udpUp = UdpCipher(connId, keys[32..], transcript);
                return new SilverSession(connId, udpPort,
                    isServer ? up : down, isServer ? down : up,
                    isServer ? udpUp : udpDown, isServer ? udpDown : udpUp);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(shared);
                CryptographicOperations.ZeroMemory(keys);
            }
        }

        private static byte[] DeriveKey(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> label, ReadOnlySpan<byte> transcript)
        {
            var key = secret.ToArray();
            var hash = new Blake2bDigest(key, 32, null, null);
            try
            {
                hash.BlockUpdate(label);
                hash.BlockUpdate(transcript);
                hash.DoFinal(key);
                return key;
            }
            finally
            {
                hash.ClearKey();
            }
        }

        private static SilverCipher TcpCipher(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> transcript)
        {
            var key = DeriveKey(secret, "silver-gate-v1/tcp"u8, transcript);
            try
            {
                return new SilverCipher(key);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        private static SilverUdpCipher UdpCipher(ulong connId, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> transcript)
        {
            var key = DeriveKey(secret, "silver-gate-v1/udp"u8, transcript);
            try
            {
                return new SilverUdpCipher(connId, key);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }
}
