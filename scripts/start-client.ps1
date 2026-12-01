param(
    [Parameter(Mandatory)][ValidateSet(1, 2, 3)][int] $ClientId,
    [switch] $Check,
    [switch] $NoBuild,
    [ValidateSet('Debug','Release')][string] $Configuration = 'Debug',
    [string] $ConfigPath
)
. (Join-Path $PSScriptRoot 'common.ps1')
$project = Join-Path $RepoRoot 'src/De6.Client.WinForms/De6.Client.WinForms.csproj'
$config = if ($ConfigPath) { [IO.Path]::GetFullPath($ConfigPath) } else { Join-Path $RepoRoot "config/lan/c$ClientId.json" }
if (!$NoBuild) { Restore-TemplateProject $project }
$appArgs = @('--config', $config)
if ($Check) { $appArgs += '--check' }
if (!$Check -and !$env:DE6_CLIENT_TLS_PINS) {
    $localPins = Join-Path (Split-Path -Parent $config) 'secrets-client-pins.json'
    if (Test-Path -LiteralPath $localPins) { $env:DE6_CLIENT_TLS_PINS = $localPins }
}
$runArgs = @('run', '--project', $project, '--configuration', $Configuration, '--no-restore')
if ($NoBuild) { $runArgs += '--no-build' }
& $DotnetPath @runArgs -- @appArgs
exit $LASTEXITCODE
