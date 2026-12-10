param([Parameter(Mandatory)][ValidateSet(1,2,3)][int] $NodeId)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$settingsPath = Join-Path $repo ".tools/lan-easy-s$NodeId.json"
try {
    Write-Host "DE6 LAN - S$NodeId"
    Write-Host 'Stop the previous case and close its Agent before changing IPs.'
    $saved = $null
    if (Test-Path -LiteralPath $settingsPath) { $saved = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json }
    if ($NodeId -eq 3 -and !$saved) {
        $choice = Read-Host 'First setup: type C to create a new LAN session, or Enter to use an existing controller'
        if ($choice -eq 'C') { & (Join-Path $PSScriptRoot 'run-lan-controller.ps1'); exit $LASTEXITCODE }
    }
    $defaultPath = if ($saved) { [string]$saved.packagePath } else { '' }
    $label = if ($NodeId -eq 3) { 'controller/profile.json path' } else { "S$NodeId package folder" }
    $entered = Read-Host "$label [$defaultPath]"
    $packagePath = if ([string]::IsNullOrWhiteSpace($entered)) { $defaultPath } else { $entered.Trim().Trim('"') }
    if ([string]::IsNullOrWhiteSpace($packagePath)) { throw 'A package/controller path is required on the first run.' }
    $packagePath = (Resolve-Path -LiteralPath $packagePath).Path
    $profilePath = if ($NodeId -eq 3) { $packagePath } else { Join-Path $packagePath 'profile.json' }
    $profile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json
    if ($NodeId -eq 3) {
        if ($profile.mode -ne 'LAN' -or $profile.profileId -ne $profile.lanSessionId) { throw 'Choose the controller session profile, not a case.' }
    } elseif ($profile.mode -ne 'LAN_NODE' -or $profile.localNodeId -ne $NodeId) { throw "Choose the package for S$NodeId." }

    $localIps = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up } |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } |
        Where-Object { $_.Address.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
            ![Net.IPAddress]::IsLoopback($_.Address) -and !$_.Address.IPAddressToString.StartsWith('169.254.') } |
        ForEach-Object { $_.Address.IPAddressToString } | Select-Object -Unique)
    Write-Host ('IPv4 on this laptop: ' + ($localIps -join ', '))
    Write-Host 'All three laptops must enter the same IP table for this session.'
    $ips = @()
    foreach ($id in 1,2,3) {
        $defaultIp = [string]($profile.nodes | Where-Object { $_.id -eq $id }).host
        if ($id -eq $NodeId -and $localIps.Count -eq 1) { $defaultIp = $localIps[0] }
        $entered = Read-Host "S$id IPv4 [$defaultIp]"
        $value = if ([string]::IsNullOrWhiteSpace($entered)) { $defaultIp } else { $entered.Trim() }
        $parsed = $null
        if (![Net.IPAddress]::TryParse($value,[ref]$parsed) -or $parsed.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork) {
            throw "S$id needs a valid IPv4 address."
        }
        $ips += $value
    }
    if (@($ips | Select-Object -Unique).Count -ne 3) { throw 'S1/S2/S3 must use three different laptop IPs.' }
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
