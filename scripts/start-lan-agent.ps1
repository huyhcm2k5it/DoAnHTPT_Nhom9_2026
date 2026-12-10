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

$transfer = Join-Path $package 'secrets-transfer.json'
$protected = $profile + '.secrets.dpapi'
$needsImport = !(Test-Path -LiteralPath $protected)
if (!$needsImport) {
    try {
        Add-Type -AssemblyName System.Security
        $probe = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($protected), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        [Array]::Clear($probe, 0, $probe.Length)
    } catch { $needsImport = $true }
}
if ($needsImport -and (Test-Path -LiteralPath $transfer)) {
    & $DotnetPath (Join-Path $RepoRoot 'tools/De6.Demo.Tool/bin/Release/net10.0/De6.Demo.Tool.dll') secrets-import $profile $transfer
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& $DotnetPath (Join-Path $RepoRoot 'src/De6.Demo.Agent/bin/Release/net10.0/De6.Demo.Agent.dll') --profile $profile --node $NodeId --repository $RepoRoot
exit $LASTEXITCODE
