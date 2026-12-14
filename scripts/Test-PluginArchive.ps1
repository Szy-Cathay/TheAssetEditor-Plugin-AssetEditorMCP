#requires -Version 7.0
# Check a local AssetEditorMCP archive without extraction, installation or executing its contents.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Archive,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string] $ExpectedVersion,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string] $ExpectedSha256,
    [string] $Manifest,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string] $ExpectedAssetEditorVersion
)
$ErrorActionPreference = 'Stop'
$allowed = (Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'PluginFiles.psd1')).Files
$source = Get-Item -LiteralPath $Archive
$file = [IO.File]::OpenRead($source.FullName)
try {
    $hash = (Get-FileHash -InputStream $file -Algorithm SHA256).Hash
    if ($ExpectedSha256 -and $hash -ne $ExpectedSha256) { throw 'Archive SHA-256 mismatch.' }
    $file.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($file, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        $seen = @{}
        $json = @{}
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if ($name -cnotin $allowed) { throw "Unexpected entry: $name" }
            if ($seen.ContainsKey($name)) { throw "Duplicate entry: $name" }
            if ($entry.Length -le 0 -or $entry.Length -gt 32MB) { throw "Unexpected size: $name" }
            if ((($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000 -or
                ($entry.ExternalAttributes -band [int][IO.FileAttributes]::ReparsePoint)) { throw "Link entry: $name" }
            $stream = $entry.Open()
            try { $seen[$name] = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ($name.EndsWith('.json')) {
                $reader = [IO.StreamReader]::new($entry.Open())
                try { $json[$name] = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable }
                finally { $reader.Dispose() }
            }
        }
        foreach ($name in $allowed) {
            if (!$seen.ContainsKey($name)) { throw "Missing entry: $name" }
        }
        $plugin = $json['plugin.json']
        if ($plugin.id -cne 'asset-editor-mcp' -or $plugin.name -cne 'AssetEditorMCP' -or
            $plugin.entryAssembly -cne 'Editors.AssetEditorMCP.dll' -or $plugin.helpPage -cne 'SETUP.txt' -or
            $plugin.version -notmatch '^\d+\.\d+\.\d+$' -or $plugin.assetEditorVersion -notmatch '^\d+\.\d+\.\d+$') {
            throw 'Unexpected plugin identity, entry point, help page or version.'
        }
        if ($ExpectedVersion -and $ExpectedVersion -cne $plugin.version) { throw 'Unexpected plugin version.' }
        if ($ExpectedAssetEditorVersion -and $ExpectedAssetEditorVersion -cne $plugin.assetEditorVersion) {
            throw "Expected AssetEditor $ExpectedAssetEditorVersion, found $($plugin.assetEditorVersion)."
        }
        if ($Manifest -and (Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash -ne $seen['plugin.json']) {
            throw 'Standalone manifest differs from plugin.json in the archive.'
        }
        foreach ($project in 'Editors.AssetEditorMCP', 'server/AssetEditorMCP.Server') {
            $deps = $json["$project.deps.json"]
            $key = [IO.Path]::GetFileName($project) + '/' + $plugin.version
            $target = $deps.targets[$deps.runtimeTarget.name]
            if ($deps.libraries[$key].type -ne 'project' -or !$target.Contains($key)) {
                throw "Project version mismatch: $project"
            }
            if ($project.StartsWith('server/')) {
                foreach ($library in $target.Values) {
                    foreach ($path in $library.runtime.Keys) {
                        $dll = 'server/' + [IO.Path]::GetFileName($path)
                        if ($dll -cnotin $allowed) { throw "Unpackaged server dependency: $dll" }
                    }
                }
            }
        }
        $runtime = $json['server/AssetEditorMCP.Server.runtimeconfig.json'].runtimeOptions
        if ($runtime.tfm -cne 'net10.0' -or $runtime.framework.name -cne 'Microsoft.NETCore.App' -or
            $runtime.framework.version -notmatch '^10\.0\.\d+$') { throw 'Unexpected server runtime.' }
        [pscustomobject]@{
            Id = $plugin.id
            Version = $plugin.version
            AssetEditorVersion = $plugin.assetEditorVersion
            FileCount = $seen.Count
            Bytes = $file.Length
            Sha256 = $hash
            ManifestSha256 = $seen['plugin.json']
        }
    } finally { $zip.Dispose() }
} finally { $file.Dispose() }
