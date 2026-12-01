param(
    [ValidateSet(1,2,3)][int] $NodeId=1,
    [string] $Database,
    [string] $SqlServer,
    [string] $ConfigPath
)
. (Join-Path $PSScriptRoot 'common.ps1')
$configFile = if ($ConfigPath) { [IO.Path]::GetFullPath($ConfigPath) } else { Join-Path $RepoRoot "config/lan/s$NodeId.json" }
$config=Get-Content -Raw -LiteralPath $configFile | ConvertFrom-Json
if ($config.nodeId -ne $NodeId -or !$config.sql) {
    throw 'The configuration must have SQL settings and match NodeId.'
}
if (!$Database) { $Database = $config.sql.database }
if (!$SqlServer) { $SqlServer = $config.sql.server }
$project=Join-Path $RepoRoot 'tools/De6.Sql.Tool/De6.Sql.Tool.csproj'
Restore-TemplateProject $project
& $DotnetPath run --project $project -c Release --no-restore -- init --database $Database --node $NodeId --dataset $config.datasetId --server $SqlServer --create
exit $LASTEXITCODE
