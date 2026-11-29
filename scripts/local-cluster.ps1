param(
    [ValidateSet('Start','Stop','Status')][string] $Action = 'Status',
    [string] $ConfigDirectory = 'config/local',
    [string] $TlsDirectory = 'data/tls',
    [string] $RunDirectory = 'data/local-run'
)
. (Join-Path $PSScriptRoot 'common.ps1')
function RepoPath([string] $value) {
    if ([IO.Path]::IsPathRooted($value)) { return [IO.Path]::GetFullPath($value) }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $value))
}
$configRoot = RepoPath $ConfigDirectory
$tlsRoot = RepoPath $TlsDirectory
$runRoot = RepoPath $RunDirectory
$hostDll = Join-Path $RepoRoot 'src/De6.Server.Host/bin/Debug/net10.0/De6.Server.Host.dll'
$recordPath = Join-Path $runRoot 'processes.json'

function RecordedProcess($record) {
    $process = Get-Process -Id $record.pid -ErrorAction SilentlyContinue
    if (!$process -or $process.StartTime.ToUniversalTime().Ticks -ne $record.startUtcTicks) { return $null }
    $details = Get-CimInstance Win32_Process -Filter "ProcessId=$($record.pid)"
    if (!$details -or !$details.CommandLine.Contains($hostDll)) { return $null }
    return $process
}

$records = @()
if (Test-Path -LiteralPath $recordPath) {
    # Windows PowerShell can emit the decoded JSON array as one pipeline object.
    # Enumerate it before wrapping so each record is checked/stopped separately.
    $records = @(Get-Content -Raw -LiteralPath $recordPath | ConvertFrom-Json | ForEach-Object { $_ })
}
if ($Action -eq 'Status') {
    foreach ($record in $records) { [pscustomobject]@{ Node = $record.nodeId; Pid = $record.pid; Running = ($null -ne (RecordedProcess $record)) } }
    if ($records.Count -eq 0) { Write-Host 'No processes recorded by this script.' }
    exit 0
}
if ($Action -eq 'Stop') {
    $stopped = 0
    foreach ($record in $records) {
        $process = RecordedProcess $record
        if ($process) {
            Stop-Process -Id $process.Id -ErrorAction Stop
            if (!$process.WaitForExit(5000)) { throw "S$($record.nodeId) did not exit within 5 seconds." }
            $stopped++
            Write-Host "Stopped recorded S$($record.nodeId), PID $($process.Id)."
        }
    }
    if ($stopped -eq 0) { Write-Host 'No recorded Hosts are running.' }
    exit 0
}
if (@($records | Where-Object { $null -ne (RecordedProcess $_) }).Count -gt 0) {
    throw 'Recorded Hosts are still running. Use Status or Stop first.'
}
if (!(Test-Path -LiteralPath $hostDll)) { throw 'Run dotnet build first.' }
if (!$env:DE6_TLS_CERTIFICATE_PASSWORD) { throw 'Set DE6_TLS_CERTIFICATE_PASSWORD before starting Hosts.' }
foreach ($node in 1..3) {
    if (!(Test-Path -LiteralPath (Join-Path $configRoot "s$node.json")) -or
        !(Test-Path -LiteralPath (Join-Path $tlsRoot "tls-s$node.json"))) { throw "Missing config or TLS settings for S$node." }
}
New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
$records = @()
$previousTls = $env:DE6_HOST_TLS_CONFIG
try {
    foreach ($node in 1..3) {
        $env:DE6_HOST_TLS_CONFIG = Join-Path $tlsRoot "tls-s$node.json"
        $config = Join-Path $configRoot "s$node.json"
        $process = Start-Process -FilePath $DotnetPath -ArgumentList @(('"' + $hostDll + '"'), '--config', ('"' + $config + '"')) `
            -WorkingDirectory $RepoRoot -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $runRoot "s$node.out.log") -RedirectStandardError (Join-Path $runRoot "s$node.err.log")
        $records += [pscustomobject]@{ nodeId = $node; pid = $process.Id; startUtcTicks = $process.StartTime.ToUniversalTime().Ticks }
        ConvertTo-Json -InputObject @($records) | Set-Content -LiteralPath $recordPath -Encoding utf8
        $ready = $false
        foreach ($attempt in 1..150) {
            $process.Refresh()
            if ($process.HasExited) { throw "S$node exited. Read $runRoot/s$node.err.log" }
            $log = Join-Path $runRoot "s$node.out.log"
            if ((Test-Path -LiteralPath $log) -and (Select-String -LiteralPath $log -SimpleMatch 'TLS listeners active' -Quiet)) { $ready = $true; break }
            Start-Sleep -Milliseconds 200
        }
        if (!$ready) { throw "S$node did not open its listeners within 30 seconds. Read $runRoot." }
    }
} finally { $env:DE6_HOST_TLS_CONFIG = $previousTls }
Write-Host "Started three Hosts in RECOVERING. Logs: $runRoot. Run --recover with the explicit recovery request to activate."
