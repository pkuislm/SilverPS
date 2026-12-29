using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;

namespace SilverPalace.Game.Battle;

/// <summary>
/// Matches the client's <c>SC_Get_Battle_Data_Rsp</c> cipher (<c>sub_14610DE10</c> / <c>sub_14610E110</c> /
/// <c>sub_146123870</c> / <c>sub_146107E70</c>) and protobuf varint row decoder (<c>sub_14610E350</c>).
/// </summary>
public static class BattleDataCipher
{
    private const uint XxteaDelta = 0x9E3779B9u;

    public static byte[] EncodeRow(IReadOnlyList<(int Tag, long Value)> fields)
    {
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            foreach (var (tag, value) in fields)
            {
                output.WriteTag(tag, WireFormat.WireType.Varint);
                output.WriteInt64(value);
            }
            output.Flush();
        }
        return stream.ToArray();
    }

    public static byte[] Encrypt(ulong roleId, uint worldId, uint attrId, ReadOnlySpan<byte> payload)
    {
        var (mode, key) = Derive(roleId, worldId, attrId);
        var rawLen = 4 + payload.Length;
        var paddedLen = mode switch
        {
            0 => (rawLen + 15) & ~15,
            1 => Math.Max(8, (rawLen + 3) & ~3),
            _ => rawLen
        };
        var buffer = new byte[paddedLen];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), (uint)payload.Length);
        payload.CopyTo(buffer.AsSpan(4));

        switch (mode)
        {
            case 0:
                using (var aes = Aes.Create())
                {
                    aes.Key = key;
                    aes.Mode = CipherMode.ECB;
                    aes.Padding = PaddingMode.None;
                    return aes.EncryptEcb(buffer, PaddingMode.None);
                }
            case 1:
                XxteaEncrypt(buffer, key);
                return buffer;
            default:
                Rc4Crypt(buffer, key);
                return buffer;
        }
    }

    public static byte[] Decrypt(ulong roleId, uint worldId, uint attrId, ReadOnlySpan<byte> ciphertext)
    {
        if (ciphertext.Length < 4) throw new CryptographicException("Battle data ciphertext too short.");
        var (mode, key) = Derive(roleId, worldId, attrId);
        var buffer = ciphertext.ToArray();

        switch (mode)
        {
            case 0:
                if ((buffer.Length & 15) != 0) throw new CryptographicException("Invalid AES-128-ECB block size.");
                using (var aes = Aes.Create())
                {
                    aes.Key = key;
                    aes.Mode = CipherMode.ECB;
                    aes.Padding = PaddingMode.None;
                    buffer = aes.DecryptEcb(buffer, PaddingMode.None);
                }
                break;
            case 1:
                if (buffer.Length < 8 || (buffer.Length & 3) != 0)
                    throw new CryptographicException("Invalid XXTEA block size.");
                XxteaDecrypt(buffer, key);
                break;
            default:
                Rc4Crypt(buffer, key);
                break;
        }

        var len = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(0, 4));
        if (len > buffer.Length - 4) throw new CryptographicException("Invalid decrypted battle data length.");
        return buffer.AsSpan(4, (int)len).ToArray();
    }

    public static (uint Mode, byte[] Key) Derive(ulong roleId, uint worldId, uint attrId)
    {
        var h0 = Fmix64(unchecked(roleId - 0x61C8864680B583EBUL));
        var h1 = Fmix64(h0 ^ unchecked((ulong)worldId - 0x40A7B892E31B1A47UL));
        var v7 = Fmix64(h1 ^ unchecked((ulong)attrId - 0x6B2FB644ECCEEE15UL));
        var mode = (uint)(Fmix64(v7 ^ 0x3C79AC492BA7B653UL) % 3UL);
        var kLo = Fmix64(v7 ^ 0xA24BAED4963EE407UL);
        var kHi = Fmix64(v7 ^ 0x9FB21C651E98DF25UL);
        var key = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(0, 8), kLo);
        BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(8, 8), kHi);
        return (mode, key);
    }

    private static ulong Fmix64(ulong k)
    {
        k ^= k >> 33;
        k = unchecked(k * 0xFF51AFD7ED558CCDUL);
        k ^= k >> 33;
        k = unchecked(k * 0xC4CEB9FE1A85EC53UL);
        k ^= k >> 33;
        return k;
    }

    private static void Rc4Crypt(Span<byte> data, ReadOnlySpan<byte> key)
    {
        Span<byte> s = stackalloc byte[256];
        for (var i = 0; i < 256; i++) s[i] = (byte)i;
        byte j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = unchecked((byte)(j + s[i] + key[i & 15]));
            (s[i], s[j]) = (s[j], s[i]);
        }
        byte x = 0;
        byte y = 0;
        for (var idx = 0; idx < data.Length; idx++)
        {
            x = unchecked((byte)(x + 1));
            y = unchecked((byte)(y + s[x]));
            (s[x], s[y]) = (s[y], s[x]);
            data[idx] ^= s[unchecked((byte)(s[x] + s[y]))];
        }
    }

    private static void XxteaEncrypt(Span<byte> data, ReadOnlySpan<byte> key)
    {
        var n = data.Length / 4;
        var v = new uint[n];
        for (var i = 0; i < n; i++) v[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i * 4, 4));
        Span<uint> k = stackalloc uint[4];
        for (var i = 0; i < 4; i++) k[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));

        var rounds = 6 + 52 / n;
        uint sum = 0;
        var z = v[n - 1];
        while (rounds-- > 0)
        {
            sum = unchecked(sum + XxteaDelta);
            var e = (sum >> 2) & 3u;
            for (var p = 0; p < n - 1; p++)
            {
                var y = v[p + 1];
                var mx = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^
                                   ((sum ^ y) + (k[(int)((p & 3u) ^ e)] ^ z)));
                z = v[p] = unchecked(v[p] + mx);
            }
            {
                var y = v[0];
                var mx = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^
                                   ((sum ^ y) + (k[(int)(((uint)(n - 1) & 3u) ^ e)] ^ z)));
                z = v[n - 1] = unchecked(v[n - 1] + mx);
            }
        }
        for (var i = 0; i < n; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.Slice(i * 4, 4), v[i]);
    }

    private static void XxteaDecrypt(Span<byte> data, ReadOnlySpan<byte> key)
    {
        var n = data.Length / 4;
        var v = new uint[n];
        for (var i = 0; i < n; i++) v[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i * 4, 4));
        Span<uint> k = stackalloc uint[4];
        for (var i = 0; i < 4; i++) k[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));

        var rounds = 6 + 52 / n;
        var sum = unchecked((uint)rounds * XxteaDelta);
        var y = v[0];
        while (rounds-- > 0)
        {
            var e = (sum >> 2) & 3u;
            for (var p = n - 1; p > 0; p--)
            {
                var z = v[p - 1];
                var mx = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^
                                   ((sum ^ y) + (k[(int)((p & 3u) ^ e)] ^ z)));
                y = v[p] = unchecked(v[p] - mx);
            }
            {
                var z = v[n - 1];
                var mx = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^
                                   ((sum ^ y) + (k[(int)e] ^ z)));
                y = v[0] = unchecked(v[0] - mx);
            }
            sum = unchecked(sum - XxteaDelta);
        }
        for (var i = 0; i < n; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.Slice(i * 4, 4), v[i]);
    }
}
