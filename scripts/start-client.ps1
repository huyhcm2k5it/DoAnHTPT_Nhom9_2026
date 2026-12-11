param(
    [Parameter(Mandatory)][ValidateSet(1, 2, 3, 4)][int] $ClientId,
    [switch] $Check,
    [switch] $NoBuild,
    [ValidateSet('Debug','Release')][string] $Configuration = 'Debug',
    [string] $ConfigPath
)
. (Join-Path $PSScriptRoot 'common.ps1')
if ($ClientId -eq 4 -and !$ConfigPath) { throw 'C4 requires -ConfigPath pointing to c4.json exported by Dashboard for the current case.' }
$project = Join-Path $RepoRoot 'src/De6.Client.WinForms/De6.Client.WinForms.csproj'
$config = if ($ConfigPath) { [IO.Path]::GetFullPath($ConfigPath) } else { Join-Path $RepoRoot "config/lan/c$ClientId.json" }
if (!$NoBuild) { Restore-TemplateProject $project }
$appArgs = @('--config', $config)
if ($Check) { $appArgs += '--check' }
if (!$Check -and !$env:DE6_CLIENT_TLS_PINS) {
    foreach ($pinName in @('client-pins.json', 'secrets-client-pins.json')) {
        $localPins = Join-Path (Split-Path -Parent $config) $pinName
        if (Test-Path -LiteralPath $localPins) { $env:DE6_CLIENT_TLS_PINS = $localPins; break }
    }
}
$runArgs = @('run', '--project', $project, '--configuration', $Configuration, '--no-restore')
if ($NoBuild) { $runArgs += '--no-build' }
& $DotnetPath @runArgs -- @appArgs
exit $LASTEXITCODE
