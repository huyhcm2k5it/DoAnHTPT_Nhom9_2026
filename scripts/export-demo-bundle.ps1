param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$target = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Choose a NEW destination directory outside the repository.' }
$sourceRoot = [IO.Path]::GetFullPath($RepoRoot).TrimEnd('\') + '\'
if (($target.TrimEnd('\') + '\').StartsWith($sourceRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Destination must be outside the repository.' }
& $DotnetPath build (Join-Path $RepoRoot 'DoAnHTPT_Nhom9_2026.sln') -c Release --configfile $TemplateNugetConfig
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
New-Item -ItemType Directory -Path $target | Out-Null
foreach ($folder in @('src','tools','tests','scripts','database')) {
    $base = Join-Path $RepoRoot $folder
    foreach ($file in Get-ChildItem -LiteralPath $base -File -Recurse) {
        $relative = $file.FullName.Substring($RepoRoot.TrimEnd('\').Length + 1)
        $relative = $relative.Replace([IO.Path]::DirectorySeparatorChar, '/')
        if ($relative -match '(^|/)obj(/|$)') { continue }
        if ($relative -match '(^|/)bin(/|$)' -and $relative -notmatch '/bin/Release/') { continue }
        # Configuration/private stores are never part of the source/build bundle.
        $inBuild = $relative -match '/bin/Release/'
        if (!$inBuild -and $file.Extension -notin @('.cs','.csproj','.ps1','.sql','.resx','.props','.targets','.config')) { continue }
        if ($inBuild -and $file.Extension -notin @('.dll','.exe','.json','.pdb')) { continue }
        $output = Join-Path $target $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $output) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $output
    }
}
foreach ($file in @('Directory.Build.props','global.json','DoAnHTPT_Nhom9_2026.sln','.gitattributes')) {
    Copy-Item -LiteralPath (Join-Path $RepoRoot $file) -Destination (Join-Path $target $file)
}
Write-Output "Bundle ready: $target. Start agents with -NoBuild. Keep node TLS packages separate."
