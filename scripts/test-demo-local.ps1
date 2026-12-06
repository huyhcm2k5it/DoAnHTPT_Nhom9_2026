param(
    [ValidateSet('ALL', 'T07', 'T08', 'T10', 'T11', 'T16', 'T17', 'T18', 'T20', 'T22', 'T29')][string] $Case = 'ALL',
    [switch] $ApprovePrimary,
    [switch] $NoBuild,
    [string] $EvidenceDirectory,
    [switch] $Regressions
)

. (Join-Path $PSScriptRoot 'common.ps1')
if (!$ApprovePrimary) { throw 'Pass -ApprovePrimary only to authorize bootstrap/promotion in NEW isolated LOCAL test profiles.' }
if (!$NoBuild) {
    & $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($Regressions) {
    $regressionArgs = @((Join-Path $RepoRoot 'tests/integration/De6.Demo.Scenarios.Tests/bin/Release/net10.0/De6.Demo.Scenarios.Tests.dll'), '--approve-primary', '--repository', $RepoRoot)
    if ($EvidenceDirectory) { $regressionArgs += @('--evidence', $EvidenceDirectory) }
    & $DotnetPath @regressionArgs
    exit $LASTEXITCODE
}

$app = Join-Path $RepoRoot 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll'
$appArgs = @($app, 'run', '--case', $Case, '--approve-primary', '--repository', $RepoRoot)
if ($EvidenceDirectory) { $appArgs += @('--evidence', $EvidenceDirectory) }
& $DotnetPath @appArgs
exit $LASTEXITCODE
