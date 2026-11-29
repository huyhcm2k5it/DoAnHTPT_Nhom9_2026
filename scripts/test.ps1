param(
    [ValidateSet('Debug', 'Release')][string] $Configuration = 'Debug',
    [switch] $Sql
)
. (Join-Path $PSScriptRoot 'common.ps1')
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$projects = @('tests/De6.Template.SmokeTests') + @(
    Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tests/unit') -Directory |
    Sort-Object Name | ForEach-Object { 'tests/unit/' + $_.Name }
)
if ($Sql) { $projects += 'tests/integration/De6.Booking.Persistence.Tests' }
foreach ($project in $projects) {
    Write-Host "Running $project"
    & $DotnetPath run --project (Join-Path $RepoRoot $project) --no-build --configuration $Configuration
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
exit 0
