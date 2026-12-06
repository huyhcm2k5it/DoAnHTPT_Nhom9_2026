param(
    [Parameter(Mandatory)][ValidateSet(1, 2, 3)][int] $NodeId,
    [Parameter(Mandatory)][string] $PackagePath,
    [switch] $NoBuild
)

. (Join-Path $PSScriptRoot 'common.ps1')
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$profile = Join-Path $package 'profile.json'
if (!(Test-Path -LiteralPath $profile)) { throw 'Package must contain profile.json.' }
if (!$NoBuild) {
    & $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

& $DotnetPath (Join-Path $RepoRoot 'src/De6.Demo.Agent/bin/Release/net10.0/De6.Demo.Agent.dll') --profile $profile --node $NodeId --repository $RepoRoot
exit $LASTEXITCODE
