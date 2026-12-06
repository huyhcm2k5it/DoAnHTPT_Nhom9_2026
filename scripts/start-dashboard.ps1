param([switch] $NoBuild)

. (Join-Path $PSScriptRoot 'common.ps1')
if (!$NoBuild) {
    & $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$exe = Join-Path $RepoRoot 'src/De6.Demo.Dashboard/bin/Release/net10.0-windows/De6.Demo.Dashboard.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Build the solution in Release first.' }
Start-Process -FilePath $exe -ArgumentList @('--repository', ('"' + $RepoRoot + '"')) -WorkingDirectory $RepoRoot
