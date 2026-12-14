#requires -Version 7.0
[CmdletBinding()]
param(
    [switch] $AllowUI,
    [switch] $AllowWrite,
    [switch] $CheckOnly,
    [ValidateSet('json','vscode','codex')][string] $ClientFormat = 'json',
    [string] $AssetEditorExe,
    [string] $PluginFolder,
    [string] $ExchangeFolder
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$AssetEditorExe) { $AssetEditorExe = Join-Path $root 'TheAssetEditor\AssetEditor\bin\Release\net10.0-windows\AssetEditor.exe' }
if (!$PluginFolder) { $PluginFolder = Join-Path ($env:AE_MCP_DEV_PLUGINS ?? (Join-Path $root 'DevPlugins')) 'asset-editor-mcp' }
if (!$ExchangeFolder) { $ExchangeFolder = Join-Path $root '.local\Exchange' }
$application = Get-Item -LiteralPath $AssetEditorExe
$plugin = (Get-Item -LiteralPath $PluginFolder).FullName
$manifest = Get-Content -LiteralPath (Join-Path $plugin 'plugin.json') -Raw | ConvertFrom-Json
$server = Get-Item -LiteralPath (Join-Path $plugin 'server\AssetEditorMCP.Server.exe')
$version = $application.VersionInfo.ProductVersion.Split('+')[0]
if ($manifest.id -ne 'asset-editor-mcp' -or $version -ne $manifest.assetEditorVersion -or
    !(Test-Path -LiteralPath (Join-Path $plugin $manifest.entryAssembly) -PathType Leaf)) {
    throw 'AssetEditor and the plugin do not match. Check the build and plugin.json.'
}
$pending = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AssetEditor\PluginChanges\Pending'
if (!$CheckOnly -and (Test-Path -LiteralPath $pending) -and (Get-ChildItem -LiteralPath $pending -File |
    Where-Object Extension -In '.install','.remove')) {
    throw 'Pending plugin changes detected. Complete them in the normal AssetEditor installation first.'
}
$exchange = [IO.Path]::GetFullPath($ExchangeFolder)
$start = [Diagnostics.ProcessStartInfo]::new($application.FullName)
$start.WorkingDirectory = $application.DirectoryName
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.Environment['ASSETEDITOR_PLUGIN_PATHS'] = $plugin
$start.Environment['ASSETEDITOR_MCP_EXCHANGE'] = $exchange
$start.Environment['ASSETEDITOR_MCP_ALLOW_UI'] = [string][int]$AllowUI.IsPresent
$start.Environment['ASSETEDITOR_MCP_ALLOW_WRITE'] = [string][int]$AllowWrite.IsPresent
if (!$CheckOnly) {
    Write-Output "# AssetEditor $version | AssetEditorMCP $($manifest.version) | UI=$AllowUI | Write=$AllowWrite"
    Write-Output "# Exchange = $exchange"
}
& $server.FullName --config $ClientFormat
if ($LASTEXITCODE) { throw 'Could not generate client configuration.' }
if ($CheckOnly) { return }
if ($AllowWrite -or $AllowUI) { [void][IO.Directory]::CreateDirectory($exchange) }
$process = [Diagnostics.Process]::Start($start)
Write-Output "# AssetEditor PID $($process.Id)"
