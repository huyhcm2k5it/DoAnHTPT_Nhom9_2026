param(
    [string] $OutputDirectory,
    [switch] $NoBuild
)

. (Join-Path $PSScriptRoot 'common.ps1')
if (!$NoBuild) {
    & $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# The .NET tool resolves its Unicode default path; Windows PowerShell 5.1 reads this script as ASCII safely.
$toolArgs = @((Join-Path $RepoRoot 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll'), 'lan-export', $RepoRoot)
if ($OutputDirectory) { $toolArgs += [IO.Path]::GetFullPath($OutputDirectory) }
& $DotnetPath @toolArgs
exit $LASTEXITCODE
