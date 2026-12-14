#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^[1-9][0-9]*$')][string] $Build = '1',
    [switch] $WithCodex,
    [switch] $CheckOnly,
    [string] $PreviousArchive
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'AssetEditorMCP.slnx'
$test = Join-Path $root 'Test.AssetEditorMCP\Test.AssetEditorMCP.csproj'
$source = Join-Path ($env:AE_MCP_DEV_PLUGINS ?? (Join-Path $root 'DevPlugins')) 'asset-editor-mcp'
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$stage = Join-Path $root ('.local\package-' + [Guid]::NewGuid().ToString('N'))
$dest = Join-Path $root "packages\test\AssetEditorMCP-$version-test.$Build.zip"
if (!$CheckOnly -and (Test-Path -LiteralPath $dest)) { throw "Test package already exists: $dest" }
dotnet build $project --configuration Release --verbosity quiet
if ($LASTEXITCODE) { throw 'Release build failed.' }
$files = (Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'PluginFiles.psd1')).Files
[void][IO.Directory]::CreateDirectory($stage)
$archive = Join-Path $stage 'candidate.zip'
$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $files) {
        $file = Get-Item -LiteralPath (Join-Path $source $name)
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link in build: $name" }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name)
    }
} finally { $zip.Dispose() }
$hostVersion = ([xml](Get-Content -LiteralPath (Join-Path $root 'TheAssetEditor\AssetEditor\AssetEditor.csproj') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$check = & (Join-Path $PSScriptRoot 'Test-PluginArchive.ps1') -Archive $archive -ExpectedVersion $version -ExpectedAssetEditorVersion $hostVersion -Manifest (Join-Path $source 'plugin.json')
Write-Output "Offline archive check passed for $($check.Id) $($check.Version), AssetEditor $($check.AssetEditorVersion), $($check.FileCount) files."
$folder = Join-Path $stage 'extracted\asset-editor-mcp'
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $folder)
foreach ($name in $files) {
    $a = Get-FileHash -LiteralPath (Join-Path $source $name)
    $b = Get-FileHash -LiteralPath (Join-Path $folder $name)
    if ($a.Hash -ne $b.Hash) { throw "Archive readback mismatch: $name" }
}
$oldFolder = $env:AE_MCP_TEST_FOLDER
$oldZip = $env:AE_MCP_TEST_ARCHIVE
$oldPrevious = $env:AE_MCP_TEST_PREVIOUS
$oldCodex = $env:AE_MCP_CODEX_EXE
try {
    $env:AE_MCP_TEST_FOLDER = $folder
    $env:AE_MCP_TEST_ARCHIVE = $archive
    # Prefer the newest older version, comparing numeric components (0.10 > 0.9).
    $previous = Get-ChildItem -LiteralPath (Join-Path $root 'packages\test') -File -Filter 'AssetEditorMCP-*-test.*.zip' -ErrorAction SilentlyContinue |
        ForEach-Object {
            if ($_.Name -match '^AssetEditorMCP-(\d+\.\d+\.\d+)-test\.(\d+)\.zip$' -and [version]$Matches[1] -lt [version]$version) {
                [pscustomobject]@{ Version = [version]$Matches[1]; Build = [int]$Matches[2]; Path = $_.FullName }
            }
        } | Sort-Object Version,Build -Descending | Select-Object -First 1
    $env:AE_MCP_TEST_PREVIOUS = if ($PreviousArchive) { (Get-Item -LiteralPath $PreviousArchive).FullName } else { $previous.Path }
    $env:AE_MCP_CODEX_EXE = if ($WithCodex) { (Get-Command codex.exe -CommandType Application).Source } else { $null }
    dotnet test $test --configuration Release --no-build --no-restore --logger 'console;verbosity=normal'
    if ($LASTEXITCODE) { throw 'Extracted package tests failed.' }
} finally {
    $env:AE_MCP_TEST_FOLDER = $oldFolder
    $env:AE_MCP_TEST_ARCHIVE = $oldZip
    $env:AE_MCP_TEST_PREVIOUS = $oldPrevious
    $env:AE_MCP_CODEX_EXE = $oldCodex
}
if ($CheckOnly) {
    Write-Output "Checks passed. Staged ZIP only: $archive"
    return
}
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
[IO.File]::Copy($archive, $dest, $false)
$hash = Get-FileHash -LiteralPath $dest
if ($hash.Hash -ne (Get-FileHash -LiteralPath $archive).Hash) { throw 'Final ZIP hash mismatch.' }
Write-Output "$($hash.Hash)  $dest"
