param(
    [string]$ResourcesDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ResourcesDir)) {
    $ResourcesDir = Join-Path $PSScriptRoot '..\Resources'
}
$ResourcesDir = (Resolve-Path -LiteralPath $ResourcesDir).Path

$snapshotPath = Join-Path $ResourcesDir 'Snapshot.json'
$indexPath = Join-Path $ResourcesDir 'Tables.json'
$shardsDir = Join-Path $ResourcesDir 'Tables'
$targetPath = Join-Path $ResourcesDir 'Tables.bin'

if (-not (Test-Path -LiteralPath $snapshotPath)) { throw "Missing $snapshotPath" }
if (-not (Test-Path -LiteralPath $indexPath)) { throw "Missing $indexPath" }
if (-not (Test-Path -LiteralPath $shardsDir)) { throw "Missing $shardsDir" }

$snapshot = Get-Content -LiteralPath $snapshotPath -Raw -Encoding UTF8 | ConvertFrom-Json
$expectedBytes = [int64]$snapshot.tables_bytes

if (-not $Force -and (Test-Path -LiteralPath $targetPath)) {
    $currentLen = (Get-Item -LiteralPath $targetPath).Length
    if ($currentLen -eq $expectedBytes) {
        Write-Host "Tables.bin already present and matches size ($expectedBytes bytes)."
        exit 0
    }
}

$code = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

public static class SpTableAssembler
{
    public static void Assemble(string resourcesDir, long expectedBytes)
    {
        string indexPath = Path.Combine(resourcesDir, "Tables.json");
        string shardsDir = Path.Combine(resourcesDir, "Tables");
        string tmpPath = Path.Combine(resourcesDir, "Tables.bin.tmp");
        string targetPath = Path.Combine(resourcesDir, "Tables.bin");

        var buffers = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var cursors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(shardsDir, "*.bin"))
        {
            string key = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            buffers[key] = File.ReadAllBytes(file);
            cursors[key] = 0;
        }

        string jsonText = File.ReadAllText(indexPath, Encoding.UTF8);
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var entries = serializer.Deserialize<List<Dictionary<string, object>>>(jsonText);

        long total = 0;
        using (var sha = SHA256.Create())
        using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
        {
            foreach (var entry in entries)
            {
                string name = (string)entry["name"];
                string relPath = (string)entry["path"];
                int size = Convert.ToInt32(entry["size"]);
                string expectedHash = (string)entry["sha256"];

                byte[] pathHash = sha.ComputeHash(Encoding.UTF8.GetBytes(relPath.ToLowerInvariant()));
                string bucket = pathHash[0].ToString("x2");

                byte[] buf;
                if (!buffers.TryGetValue(bucket, out buf))
                    throw new FileNotFoundException("Missing table shard " + bucket + ".bin for " + name);
                int pos = cursors[bucket];
                if (pos + size > buf.Length)
                    throw new InvalidDataException("Shard " + bucket + ".bin truncated at " + name);

                byte[] sliceHash = sha.ComputeHash(buf, pos, size);
                string actualHex = BitConverter.ToString(sliceHash).Replace("-", "").ToLowerInvariant();
                if (!string.Equals(actualHex, expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 mismatch for " + name + " in shard " + bucket + ".bin");

                dst.Write(buf, pos, size);
                cursors[bucket] = pos + size;
                total += size;
            }
        }

        foreach (var kv in cursors)
        {
            int remaining = buffers[kv.Key].Length - kv.Value;
            if (remaining != 0)
                throw new InvalidDataException("Shard " + kv.Key + ".bin has " + remaining + " trailing unread bytes.");
        }
        if (total != expectedBytes)
            throw new InvalidDataException("Assembled Tables.bin size " + total + " != expected " + expectedBytes);

        if (File.Exists(targetPath)) File.Delete(targetPath);
        File.Move(tmpPath, targetPath);
    }
}
'@

if (-not ("SpTableAssembler" -as [type])) {
    Add-Type -TypeDefinition $code -ReferencedAssemblies @('System.Web.Extensions')
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
[SpTableAssembler]::Assemble($ResourcesDir, $expectedBytes)
$sw.Stop()
Write-Host ("Assembled Tables.bin ({0:N0} bytes) from shards in {1:N0} ms." -f $expectedBytes, $sw.Elapsed.TotalMilliseconds)
