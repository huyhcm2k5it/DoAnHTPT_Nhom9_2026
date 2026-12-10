param(
    [Parameter(Mandatory)][ValidateSet(1,2,3)][int] $NodeId,
    [Parameter(Mandatory)][string] $PackagePath,
    [Parameter(Mandatory)][string] $S1Ip,
    [Parameter(Mandatory)][string] $S2Ip,
    [Parameter(Mandatory)][string] $S3Ip
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$profilePath = Join-Path $package 'profile.json'
$expectedPath = Join-Path $package 'source-manifest.json'
if (!(Test-Path -LiteralPath $profilePath) -or !(Test-Path -LiteralPath $expectedPath)) {
    throw 'Use an S3 node package created by the new stable-IP release (profile + source-manifest).'
}
$publicProfile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json
if ($publicProfile.mode -ne 'LAN_NODE' -or $publicProfile.localNodeId -ne $NodeId) { throw "This package is not S$NodeId." }
$expected = Get-Content -LiteralPath $expectedPath -Raw | ConvertFrom-Json
if ($expected.baseCommit -notmatch '^[0-9a-fA-F]{40}$') { throw 'S3 package has no valid release commit.' }
$release = & (Join-Path $PSScriptRoot 'prepare-lan-release.ps1') -Commit $expected.baseCommit
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $release)) { throw 'Release preparation failed.' }
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
# prepare-lan-release has just verified the cached files (or captured the fresh build).
$verified = Get-Content -LiteralPath (Join-Path $release 'source-manifest.json') -Raw | ConvertFrom-Json
if ($verified.sourceSha256 -ne $expected.sourceSha256) {
    throw 'S1/S2/S3 DLL or source differs from S3. Do not start this Agent.'
}

$ownIp = @($S1Ip,$S2Ip,$S3Ip)[$NodeId-1]
$localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
    Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up } |
    ForEach-Object { $_.GetIPProperties().UnicastAddresses } |
    ForEach-Object { $_.Address.IPAddressToString })
if ($ownIp -notin $localIps) { throw "S$NodeId IP $ownIp is not assigned to this laptop. Current addresses: $($localIps -join ', ')" }

Write-Host "Release verified. Starting S$NodeId Agent at $ownIp`:9200."
& (Join-Path $release 'scripts/start-lan-agent.ps1') -NodeId $NodeId -PackagePath $package -NoBuild -S1Ip $S1Ip -S2Ip $S2Ip -S3Ip $S3Ip
exit $LASTEXITCODE
