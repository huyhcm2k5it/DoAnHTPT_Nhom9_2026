param(
    [string] $ControllerPath,
    [string] $S1Ip,
    [string] $S2Ip,
    [string] $S3Ip
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

if (!$ControllerPath) {
    $release = & (Join-Path $PSScriptRoot 'prepare-lan-release.ps1')
    Write-Host "First setup: create the LAN session in Dashboard from $release"
    & (Join-Path $release 'scripts/start-dashboard.ps1') -NoBuild -Lan
    exit $LASTEXITCODE
}
if (@($S1Ip,$S2Ip,$S3Ip) | Where-Object { [string]::IsNullOrWhiteSpace($_) } | Measure-Object | Select-Object -ExpandProperty Count) {
    throw 'Provide all three current IP addresses.'
}
$controller = (Resolve-Path -LiteralPath $ControllerPath).Path
$profile = Get-Content -LiteralPath $controller -Raw | ConvertFrom-Json
if ($profile.mode -ne 'LAN' -or $profile.profileId -ne $profile.lanSessionId) { throw 'Select controller/profile.json of the LAN session.' }
. (Join-Path $PSScriptRoot 'lan-input.ps1')
Assert-LanInputs -NodeId 3 -Addresses @($S1Ip,$S2Ip,$S3Ip) -Profile $profile
$expectedPath = Join-Path (Split-Path -Parent $controller) 'source-manifest.json'
$expected = Get-Content -LiteralPath $expectedPath -Raw | ConvertFrom-Json
$release = & (Join-Path $PSScriptRoot 'prepare-lan-release.ps1') -Commit $expected.baseCommit
if ([IO.Path]::GetFullPath($profile.repository) -ne [IO.Path]::GetFullPath($release)) {
    throw 'Controller points to another release. Create one new session from the stable-IP release.'
}
$verified = Get-Content -LiteralPath (Join-Path $release 'source-manifest.json') -Raw | ConvertFrom-Json
if ($verified.sourceSha256 -ne $expected.sourceSha256) { throw 'Controller release differs from its session manifest.' }
$session = Split-Path -Parent (Split-Path -Parent $controller)
$s3Package = Join-Path $session 'S3'
if (!(Test-Path -LiteralPath $s3Package)) { throw 'S3 node package is missing beside controller.' }
$nodeProfile = Get-Content -LiteralPath (Join-Path $s3Package 'profile.json') -Raw | ConvertFrom-Json
$nodeManifest = Get-Content -LiteralPath (Join-Path $s3Package 'source-manifest.json') -Raw | ConvertFrom-Json
if ($nodeProfile.mode -ne 'LAN_NODE' -or $nodeProfile.localNodeId -ne 3 -or
    $nodeProfile.lanSessionId -ne $profile.lanSessionId -or $nodeManifest.sourceSha256 -ne $verified.sourceSha256) {
    throw 'S3 node package differs from this controller session or release.'
}
$localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
    Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up } |
    ForEach-Object { $_.GetIPProperties().UnicastAddresses } | ForEach-Object { $_.Address.IPAddressToString })
if ($S3Ip -notin $localIps) { throw "S3 IP $S3Ip is not assigned to this laptop." }
& $DotnetPath (Join-Path $release 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') lan-readdress $controller $release 0 $S1Ip $S2Ip $S3Ip
if ($LASTEXITCODE -ne 0) { throw 'Controller IP update failed.' }
& (Join-Path $release 'scripts/start-dashboard.ps1') -NoBuild -LanProfile $controller
Write-Host 'Dashboard opened. S3 Agent starts in this terminal; connect when all three Agents are READY.'
& (Join-Path $release 'scripts/start-lan-agent.ps1') -NodeId 3 -PackagePath $s3Package -NoBuild -S1Ip $S1Ip -S2Ip $S2Ip -S3Ip $S3Ip
exit $LASTEXITCODE
