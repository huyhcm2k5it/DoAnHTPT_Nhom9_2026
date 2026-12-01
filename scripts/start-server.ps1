param(
    [Parameter(Mandatory)][ValidateSet(1, 2, 3)][int] $NodeId,
    [switch] $Check,
    [switch] $CheckSql,
    [switch] $NoBuild,
    [string] $ConfigPath,
    [ValidateSet('Debug','Release')][string] $Configuration = 'Debug'
)
. (Join-Path $PSScriptRoot 'common.ps1')
if ($Check -and $CheckSql) { throw 'Choose either Check or CheckSql.' }
$project = Join-Path $RepoRoot 'src/De6.Server.Host/De6.Server.Host.csproj'
$config = if ($ConfigPath) { [IO.Path]::GetFullPath($ConfigPath) } else { Join-Path $RepoRoot "config/lan/s$NodeId.json" }
if (!$NoBuild) { Restore-TemplateProject $project }
$appArgs = @('--config', $config)
if ($Check) { $appArgs += '--check' }
if ($CheckSql) { $appArgs += '--check-sql' }
$runArgs = @('run', '--project', $project, '--configuration', $Configuration, '--no-restore')
if ($NoBuild) { $runArgs += '--no-build' }
$previousTls = $env:DE6_HOST_TLS_CONFIG
$previousPassword = $env:DE6_TLS_CERTIFICATE_PASSWORD
try {
    if (!$Check -and !$CheckSql -and !$env:DE6_HOST_TLS_CONFIG) {
        $configDirectory = Split-Path -Parent $config
        $tlsConfig = Join-Path $configDirectory "secrets-s$NodeId.json"
        $settingsPath = Join-Path $configDirectory 'secrets-demo-settings.json'
        if (Test-Path -LiteralPath $tlsConfig) {
            $env:DE6_HOST_TLS_CONFIG = $tlsConfig
            if (!$env:DE6_TLS_CERTIFICATE_PASSWORD -and (Test-Path -LiteralPath $settingsPath)) {
                $settings = Get-Content -Raw -LiteralPath $settingsPath | ConvertFrom-Json
                $env:DE6_TLS_CERTIFICATE_PASSWORD = $settings.pfxPassword
            }
        }
    }
    & $DotnetPath @runArgs -- @appArgs
    $result = $LASTEXITCODE
} finally {
    $env:DE6_HOST_TLS_CONFIG = $previousTls
    $env:DE6_TLS_CERTIFICATE_PASSWORD = $previousPassword
}
exit $result
