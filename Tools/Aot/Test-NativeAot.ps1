param(
    [string]$Snapshot = '',
    [string]$PublishDir = '',
    [switch]$Replay
)

$ErrorActionPreference = 'Stop'
$serverRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ([string]::IsNullOrWhiteSpace($Snapshot)) {
    $localRes = Join-Path $serverRoot 'Resources'
    if (Test-Path -LiteralPath (Join-Path $localRes 'Snapshot.json')) {
        $Snapshot = $localRes
    } else {
        $Snapshot = Join-Path $serverRoot '..\Resources'
    }
}
$Snapshot = (Resolve-Path -LiteralPath $Snapshot).Path

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    if (Test-Path -LiteralPath (Join-Path $serverRoot '..\SilverPalacePS.sln')) {
        $PublishDir = Join-Path $serverRoot '..\publish'
    } else {
        $PublishDir = Join-Path $serverRoot 'publish'
    }
}
$PublishDir = [IO.Path]::GetFullPath($PublishDir)

Push-Location $serverRoot
try {
    Write-Host "Publishing Native AOT SPServer to $PublishDir ..."
    dotnet publish SPServer.csproj -c Release -r win-x64 -p:PublishProfile=NativeAot "-p:ResourceRoot=$Snapshot" -o $PublishDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "Native AOT publish failed with exit code $LASTEXITCODE" }

    $exe = Join-Path $PublishDir 'SPServer.exe'
    $dll = Join-Path $PublishDir 'SPServer.dll'
    $rtcfg = Join-Path $PublishDir 'SPServer.runtimeconfig.json'
    $bm = Join-Path $PublishDir 'Resources\BattleMonsters.json'

    if (-not (Test-Path -LiteralPath $exe)) { throw "Missing native executable: $exe" }
    if (Test-Path -LiteralPath $dll) { throw "Expected Native AOT binary, but found managed assembly: $dll" }
    if (Test-Path -LiteralPath $rtcfg) { throw "Expected Native AOT binary, but found runtimeconfig.json: $rtcfg" }
    if (-not (Test-Path -LiteralPath $bm)) { throw "Missing bundled BattleMonsters.json: $bm" }

    $exeSizeMB = [Math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 2)
    Write-Host "Verified standalone Native AOT executable: $exe ($exeSizeMB MB)"

    & $exe --aot-self-test --snapshot $Snapshot
    if ($LASTEXITCODE -ne 0) { throw "Native AOT self-test failed with exit code $LASTEXITCODE" }

    if ($Replay) {
        $capture = 'F:\SilverPalaceLauncherCN\Silver Palace\SilverPS\captures\official\packets\20261226_190847_672_p13332_s0001.jsonl'
        if (Test-Path -LiteralPath $capture) {
            Write-Host "Running official capture replay on Native AOT binary..."
            $tmpReport = Join-Path ([IO.Path]::GetTempPath()) "sp-aot-replay-$([Guid]::NewGuid().ToString('N')).html"
            try {
                & $exe --replay $capture --snapshot $Snapshot --strict-missing --report $tmpReport
                if ($LASTEXITCODE -ne 0) { throw "Native AOT official replay failed with exit code $LASTEXITCODE" }
            }
            finally {
                Remove-Item -LiteralPath $tmpReport -Force -ErrorAction SilentlyContinue
            }
        }
        else {
            Write-Warning "Official capture not found at $capture; skipping replay."
        }
    }
}
finally {
    Pop-Location
}
