using System.Security.Cryptography;
using System.Text;

namespace SilverPalace.Http.Services;

public sealed class LysKeyRing : IDisposable
{
    private readonly ECDiffieHellman _keyPair;
    private readonly ECParameters _parameters;
    private readonly byte[] _signKey;
    private bool _disposed;

    public LysKeyRing(DispatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _signKey = Encoding.ASCII.GetBytes(LysCryptoConstants.DefaultSignKeyAscii);
        _keyPair = LoadOrCreateKeyPair(options);
        _parameters = _keyPair.ExportParameters(includePrivateParameters: true);
        ServerPublicKeyBase64 = Convert.ToBase64String(_keyPair.ExportSubjectPublicKeyInfo());
    }

    public string ServerPublicKeyBase64 { get; }

    public ECDsa CreateSigningKey()
    {
        ThrowIfDisposed();
        return ECDsa.Create(_parameters);
    }

    public byte[] DecryptRequest(
        string service,
        string clientPublicKeySpkiBase64,
        string requestBodyBase64,
        string timestamp,
        string nonce,
        string? requestSignHeader,
        out byte[] sessionKey)
    {
        ThrowIfDisposed();
        using var server = new LysCryptoServer(CloneKeyPair(), service, _signKey);
        return server.DecryptClientRequestBase64(
            clientPublicKeySpkiBase64,
            requestBodyBase64,
            timestamp,
            nonce,
            requestSignHeader,
            out sessionKey);
    }

    public (string EncryptedBase64, string ResponseSign) EncryptResponse(
        string service,
        ReadOnlySpan<byte> sessionKey,
        ReadOnlySpan<byte> plaintextResponse,
        string requestTimestamp,
        string requestNonce)
    {
        ThrowIfDisposed();
        using var server = new LysCryptoServer(CloneKeyPair(), service, _signKey);
        return server.EncryptAndSignResponse(sessionKey, plaintextResponse, requestTimestamp, requestNonce);
    }

    private ECDiffieHellman CloneKeyPair() => ECDiffieHellman.Create(_parameters);

    private static ECDiffieHellman LoadOrCreateKeyPair(DispatchOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.LysPrivateKeyPem))
        {
            var ecdh = ECDiffieHellman.Create();
            ecdh.ImportFromPem(options.LysPrivateKeyPem);
            return ecdh;
        }

        if (!string.IsNullOrWhiteSpace(options.LysKeyFile) && File.Exists(options.LysKeyFile))
        {
            var pem = File.ReadAllText(options.LysKeyFile, Encoding.ASCII);
            var ecdh = ECDiffieHellman.Create();
            ecdh.ImportFromPem(pem);
            return ecdh;
        }

        var generated = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        if (!string.IsNullOrWhiteSpace(options.LysKeyFile))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(options.LysKeyFile));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var pem = generated.ExportPkcs8PrivateKeyPem();
            var temp = options.LysKeyFile + ".tmp";
            File.WriteAllText(temp, pem, Encoding.ASCII);
            File.Move(temp, options.LysKeyFile, overwrite: true);
        }
        return generated;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LysKeyRing));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _keyPair.Dispose();
    }
}
