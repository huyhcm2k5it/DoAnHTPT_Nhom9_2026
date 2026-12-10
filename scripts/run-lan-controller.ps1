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
    & (Join-Path $release 'scripts/start-dashboard.ps1') -NoBuild
    exit $LASTEXITCODE
}
if (@($S1Ip,$S2Ip,$S3Ip) | Where-Object { [string]::IsNullOrWhiteSpace($_) } | Measure-Object | Select-Object -ExpandProperty Count) {
    throw 'Provide all three current IP addresses.'
}
$controller = (Resolve-Path -LiteralPath $ControllerPath).Path
$profile = Get-Content -LiteralPath $controller -Raw | ConvertFrom-Json
if ($profile.mode -ne 'LAN' -or $profile.profileId -ne $profile.lanSessionId) { throw 'Select controller/profile.json of the LAN session.' }
$expectedPath = Join-Path (Split-Path -Parent $controller) 'source-manifest.json'
$expected = Get-Content -LiteralPath $expectedPath -Raw | ConvertFrom-Json
$release = & (Join-Path $PSScriptRoot 'prepare-lan-release.ps1') -Commit $expected.baseCommit
if ([IO.Path]::GetFullPath($profile.repository) -ne [IO.Path]::GetFullPath($release)) {
    throw 'Controller points to another release. Create one new session from the stable-IP release.'
}
& $DotnetPath (Join-Path $release 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') lan-manifest-check $release $expectedPath
if ($LASTEXITCODE -ne 0) { throw 'Controller release differs from its session manifest.' }
& $DotnetPath (Join-Path $release 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') lan-readdress $controller $release 0 $S1Ip $S2Ip $S3Ip
if ($LASTEXITCODE -ne 0) { throw 'Controller IP update failed.' }
$session = Split-Path -Parent (Split-Path -Parent $controller)
$s3Package = Join-Path $session 'S3'
if (!(Test-Path -LiteralPath $s3Package)) { throw 'S3 node package is missing beside controller.' }

& (Join-Path $release 'scripts/start-dashboard.ps1') -NoBuild
Write-Host 'Dashboard opened. S3 Agent starts in this terminal; connect when all three Agents are READY.'
& (Join-Path $PSScriptRoot 'run-lan-node.ps1') -NodeId 3 -PackagePath $s3Package -S1Ip $S1Ip -S2Ip $S2Ip -S3Ip $S3Ip
exit $LASTEXITCODE
