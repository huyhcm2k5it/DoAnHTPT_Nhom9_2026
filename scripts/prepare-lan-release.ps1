param([string] $Commit = 'HEAD')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
if ($Commit -ne 'HEAD' -and $Commit -notmatch '^[0-9a-fA-F]{40}$') { throw 'Commit must be HEAD or the full S3 commit hash.' }

$sdk = (& $DotnetPath --version).Trim()
if ($LASTEXITCODE -ne 0 -or $sdk -ne '10.0.404') {
    throw "LAN reproducible build needs .NET SDK 10.0.404. Found: $sdk. Install it once or use .tools/dotnet."
}

if ($Commit -eq 'HEAD') {
    & git -C $RepoRoot diff --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Commit source changes before preparing the S3 release.' }
    & git -C $RepoRoot diff --cached --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Commit staged source changes before preparing the S3 release.' }
}
try {
    $ErrorActionPreference = 'Continue'
    $commitId = (& git -C $RepoRoot rev-parse "$Commit`^{commit}" 2>$null)
    $resolveCode = $LASTEXITCODE
} finally { $ErrorActionPreference = 'Stop' }
if ($resolveCode -ne 0 -or !$commitId) {
    & git -C $RepoRoot fetch --quiet origin develop
    if ($LASTEXITCODE -ne 0) { throw 'Cannot fetch the release commit from origin/develop.' }
    try {
        $ErrorActionPreference = 'Continue'
        $commitId = (& git -C $RepoRoot rev-parse "$Commit`^{commit}" 2>$null)
        $resolveCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop' }
    if ($resolveCode -ne 0 -or !$commitId) { throw 'The S3 release commit is not available. Fetch the same shared branch used by S3, then run again.' }
}
$commitId = @($commitId)[-1].Trim()
if ($commitId -notmatch '^[0-9a-fA-F]{40}$') { throw 'Invalid release commit.' }

$releases = Join-Path $RepoRoot '.tools/lan-releases'
New-Item -ItemType Directory -Path $releases -Force | Out-Null
$name = $commitId.Substring(0,12) + '-sdk' + $sdk
$target = Join-Path $releases $name
$env:DOTNET_ROOT = Split-Path -Parent $DotnetPath
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

if (Test-Path -LiteralPath $target) {
    Write-Host "Checking saved release $name..."
    $marker = Join-Path $target 'lan-release.json'
    $manifest = Join-Path $target 'source-manifest.json'
    if (!(Test-Path -LiteralPath $marker) -or !(Test-Path -LiteralPath $manifest)) { throw "Incomplete cached release: $target" }
    $identity = Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
    if ($identity.commit -ne $commitId -or $identity.sdkVersion -ne $sdk) { throw "Cached release identity differs: $target" }
    & $DotnetPath (Join-Path $target 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') lan-manifest-check $target $manifest > $null
    if ($LASTEXITCODE -ne 0) { throw "Cached release changed; stop its processes and choose a clean release: $target" }
    Write-Output $target
    return
}

Write-Host "Preparing release $name for the first time. Later runs reuse it."
$staging = Join-Path $releases ('_building-' + [guid]::NewGuid().ToString('N'))
$archive = Join-Path $releases ('_source-' + [guid]::NewGuid().ToString('N') + '.zip')
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    & git -C $RepoRoot archive --format=zip --output=$archive $commitId
    if ($LASTEXITCODE -ne 0) { throw 'Cannot archive the selected commit.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $staging
    Remove-Item -LiteralPath $archive
    $marker = '{"commit":"' + $commitId + '","sdkVersion":"' + $sdk + '","format":1}'
    [IO.File]::WriteAllText((Join-Path $staging 'lan-release.json'), $marker, [Text.UTF8Encoding]::new($false))
    $log = Join-Path $staging 'build.log'
    Write-Host "Building the shared release. Progress log: $log"
    try {
        # Windows PowerShell 5.1 turns redirected native stderr into error records.
        # Preserve the output and decide success from dotnet's exit code.
        $ErrorActionPreference = 'Continue'
        & $DotnetPath build (Join-Path $staging 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile (Join-Path $staging 'scripts/nuget-template.config') -p:SourceRevisionId=$commitId -p:ContinuousIntegrationBuild=true -p:NuGetAudit=false -nologo *> $log
        $buildCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = 'Stop' }
    if ($buildCode -ne 0) { throw "Release build failed (exit $buildCode); inspect $log" }
    & $DotnetPath (Join-Path $staging 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') lan-manifest-capture $staging (Join-Path $staging 'source-manifest.json')
    if ($LASTEXITCODE -ne 0) { throw 'Release manifest capture failed.' }
    $boundary = [IO.Path]::GetFullPath($releases).TrimEnd('\') + '\'
    foreach ($candidate in @($staging,$target)) {
        if (![IO.Path]::GetFullPath($candidate).StartsWith($boundary,[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Release path escaped its installation directory.'
        }
    }
    Move-Item -LiteralPath $staging -Destination $target
    Write-Output $target
}
finally {
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
}
