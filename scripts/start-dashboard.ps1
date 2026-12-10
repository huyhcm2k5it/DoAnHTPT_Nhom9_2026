param([switch] $NoBuild, [string] $LanProfile, [switch] $Lan)

. (Join-Path $PSScriptRoot 'common.ps1')
if (!$NoBuild -and (Test-Path -LiteralPath (Join-Path $RepoRoot 'lan-release.json'))) {
    throw 'This is a verified LAN release. Start Dashboard with -NoBuild.'
}
if (!$NoBuild) {
    & $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$exe = Join-Path $RepoRoot 'src/De6.Demo.Dashboard/bin/Release/net10.0-windows/De6.Demo.Dashboard.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Build the solution in Release first.' }
$arguments = @('--repository', ('"' + $RepoRoot + '"'))
if ($LanProfile) { $arguments += @('--lan-profile', ('"' + [IO.Path]::GetFullPath($LanProfile) + '"')) }
elseif ($Lan) { $arguments += '--lan' }
Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $RepoRoot
