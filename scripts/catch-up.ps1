param(
    [Parameter(Mandatory)][ValidateSet(1,2,3)][int] $SourceNodeId,
    [Parameter(Mandatory)][ValidateSet(1,2,3)][int] $TargetNodeId,
    [string] $AdminConfigPath = 'data/tls-lan/admin-bootstrap.json',
    [string] $ConfigDirectory = 'config/lan',
    [string] $RequestPath,
    [ValidateSet('Debug', 'Release')][string] $Configuration = 'Release'
)
. (Join-Path $PSScriptRoot 'common.ps1')
if ($SourceNodeId -eq $TargetNodeId) { throw 'Source and target must be different nodes.' }
$hostDll = Join-Path $RepoRoot "src/De6.Server.Host/bin/$Configuration/net10.0/De6.Server.Host.dll"
if (!(Test-Path -LiteralPath $hostDll)) {
    throw "Host build not found at $hostDll. Run ./scripts/build.ps1 -Configuration $Configuration first."
}
if (!$env:DE6_ADMIN_CERTIFICATE_PASSWORD) {
    $secret = Read-Host 'Admin PFX password' -AsSecureString
    $env:DE6_ADMIN_CERTIFICATE_PASSWORD = [System.Net.NetworkCredential]::new('', $secret).Password
}
$admin = Get-Content -Raw -LiteralPath $AdminConfigPath | ConvertFrom-Json
if (!$RequestPath) { $RequestPath = Join-Path $RepoRoot ('data/catch-up-' + [guid]::NewGuid().ToString('N') + '.json') }
$requestFullPath = [IO.Path]::GetFullPath($RequestPath)
if (Test-Path -LiteralPath $requestFullPath) {
    $request = Get-Content -Raw -LiteralPath $requestFullPath | ConvertFrom-Json
    if ($request.kind -ne 'CatchUp' -or $request.sourceNodeId -ne $SourceNodeId -or $request.returningNodeId -ne $TargetNodeId) {
        throw 'Existing request does not match these catch-up participants. Resume with the original arguments.'
    }
} else {
    $request = [ordered]@{
        runId = [guid]::NewGuid().ToString(); kind = 'CatchUp'; participants = @($SourceNodeId,$TargetNodeId)
        sourceNodeId = $SourceNodeId; returningNodeId = $TargetNodeId
        adminCertificatePath = $admin.adminCertificatePath; operatorId = $admin.operatorId; serverPins = $admin.serverPins
    }
    $parent = [IO.Path]::GetDirectoryName($requestFullPath)
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    [IO.File]::WriteAllText($requestFullPath, ($request | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
}
Write-Host "Catch-up request: $requestFullPath. Keep this path to resume the same RunId if interrupted."
$config = Join-Path $ConfigDirectory "s$SourceNodeId.json"
& $DotnetPath $hostDll --config $config --recover $requestFullPath
exit $LASTEXITCODE
