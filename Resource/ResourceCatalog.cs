using System.Security.Cryptography;
using System.Text.Json;
using Pb.Resource;
using SilverPalace.Network;

namespace SilverPalace.Resource;

/// <summary>Read-only view of one exported resource snapshot.</summary>
public sealed class ResourceCatalog
{
    public string Version { get; }
    public string Coverage { get; }
    public string ContentHash { get; }
    public int TableCount { get; }
    public TableManager Tables { get; }
    public IReadOnlyDictionary<int, CommandInfo> Commands { get; }
    public int MessageCount { get; }

    public static ResourceCatalog Load(string snapshotDirectory, IEnumerable<string>? preload = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotDirectory);
        try
        {
            return new ResourceCatalog(Path.GetFullPath(snapshotDirectory), preload ?? [TableNames.Items]);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                   or FormatException or OverflowException)
        {
            throw new InvalidDataException($"Invalid resource snapshot '{snapshotDirectory}': {ex.Message}", ex);
        }
    }

    private ResourceCatalog(string directory, IEnumerable<string> preload)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "Snapshot.json")));
        var snapshot = manifest.RootElement;
        Version = snapshot.GetProperty("versions").Text("installed");
        Coverage = snapshot.Text("coverage");
        ContentHash = snapshot.Text("content_sha256");
        TableCount = snapshot.GetProperty("stats").GetProperty("tables").GetInt32();
        if (string.IsNullOrWhiteSpace(Version) || string.IsNullOrWhiteSpace(Coverage) ||
            ContentHash.Length != 64 || !ContentHash.All(Uri.IsHexDigit) || TableCount <= 0)
            throw new InvalidDataException("Invalid Snapshot.json metadata.");

        using var compiled = typeof(ResourceEnvelope).Assembly.GetManifestResourceStream("Pb.Resource.Gameplay.proto")
            ?? throw new InvalidDataException("Missing embedded Pb.Resource.Gameplay.proto.");
        if (!Convert.ToHexString(SHA256.HashData(compiled)).Equals(snapshot.Text("gameplay_sha256"),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Gameplay.proto changed. Rebuild SilverPalace for this snapshot.");
        Tables = new TableManager(directory, snapshot, TableCount, preload);

        var protocolStats = snapshot.GetProperty("protocols");
        MessageCount = protocolStats.GetProperty("messages").GetInt32();
        Commands = ProtocolIndex.Read(Path.Combine(directory, "Protocols"), protocolStats);
    }

}

internal static class SnapshotChecks
{
    public static string Text(this JsonElement element, string key) =>
        element.GetProperty(key).GetString() ?? throw new InvalidDataException($"Missing string '{key}'.");

    public static void VerifyHash(byte[] data, string hash, string name)
    {
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{name} SHA-256 mismatch.");
    }
}
