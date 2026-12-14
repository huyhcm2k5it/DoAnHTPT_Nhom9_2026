param(
    [Parameter(Mandatory)][ValidateSet(1,2,3)][int] $NodeId,
    [switch] $Console
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lan-input.ps1')
. (Join-Path $PSScriptRoot 'lan-launcher.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$settingsPath = Join-Path $repo ".tools/lan-easy-s$NodeId.json"
try {
    $saved = $null
    if (Test-Path -LiteralPath $settingsPath) {
        try { $saved = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json }
        catch { Write-Warning 'Ignoring unreadable launcher settings.' }
    }
    $localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up } |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } |
        Where-Object { $_.Address.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
            ![Net.IPAddress]::IsLoopback($_.Address) -and !$_.Address.IPAddressToString.StartsWith('169.254.') } |
        ForEach-Object { $_.Address.IPAddressToString } | Select-Object -Unique)
    $defaultPath = if ($saved) { [string]$saved.packagePath } else { '' }
    if ($Console) {
        Write-Host "DE6 LAN - S$NodeId"
        if ($NodeId -eq 3 -and !$saved -and (Read-Host 'Type C for a new LAN session or Enter to load a controller') -eq 'C') {
            & (Join-Path $PSScriptRoot 'run-lan-controller.ps1')
            exit $LASTEXITCODE
        }
        $entered = Read-Host "S$NodeId package or controller [$defaultPath]"
        if ($entered.Trim()) { $defaultPath = $entered }
        $package = Resolve-LanPackage $NodeId $defaultPath
        $packagePath = $package.Path
        Write-Host ('IPv4 on this laptop: ' + ($localIps -join ', '))
        $ips = foreach ($id in 1,2,3) {
            $defaultIp = [string]($package.Profile.nodes | Where-Object { $_.id -eq $id }).host
            if ($id -eq $NodeId -and $localIps.Count -eq 1) { $defaultIp = $localIps[0] }
            $entered = Read-Host "S$id IPv4 [$defaultIp]"
            if ($entered.Trim()) { $entered.Trim() } else { $defaultIp }
        }
        Assert-LanInputs -NodeId $NodeId -Addresses $ips -Profile $package.Profile
    } else {
        $selection = Show-LanLauncher -NodeId $NodeId -DefaultPath $defaultPath -LocalIps $localIps
        if (!$selection) { exit 0 }
        if ($NodeId -eq 3 -and $selection.Create) {
            & (Join-Path $PSScriptRoot 'run-lan-controller.ps1')
            exit $LASTEXITCODE
        }
        $packagePath = $selection.Path
        $ips = $selection.Addresses
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $settingsPath) -Force | Out-Null
    @{ packagePath=$packagePath; nodeId=$NodeId } | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding UTF8
    if ($NodeId -eq 3) {
        & (Join-Path $PSScriptRoot 'run-lan-controller.ps1') -ControllerPath $packagePath -S1Ip $ips[0] -S2Ip $ips[1] -S3Ip $ips[2]
    } else {
        & (Join-Path $PSScriptRoot 'run-lan-node.ps1') -NodeId $NodeId -PackagePath $packagePath -S1Ip $ips[0] -S2Ip $ips[1] -S3Ip $ips[2]
    }
    exit $LASTEXITCODE
}
catch {
    Write-Host ('Cannot start: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
