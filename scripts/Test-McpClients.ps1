#requires -Version 7.0
[CmdletBinding()]
param([string] $PluginArchive)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$path = Join-Path $root '.local\clients-090'
$python = Join-Path $path 'venv\Scripts\python.exe'
if (!(Test-Path -LiteralPath $python)) {
    uv venv --python 3.12 (Join-Path $path 'venv')
    if ($LASTEXITCODE) { throw 'Could not create the Python test environment.' }
}
uv pip install --python $python 'mcp==2.3.0'
if ($LASTEXITCODE) { throw 'Python SDK install failed.' }
if (!(Test-Path (Join-Path $path 'node_modules\@modelcontextprotocol\sdk\package.json')) -or
    (Get-Content (Join-Path $path 'node_modules\@modelcontextprotocol\sdk\package.json') -Raw | ConvertFrom-Json).version -ne '1.32.2') {
    npm install --prefix $path --ignore-scripts --no-audit --no-fund --save-exact '@modelcontextprotocol/sdk@1.32.2'
    if ($LASTEXITCODE) { throw 'TypeScript SDK install failed.' }
}
$oldArchive = $env:AE_MCP_TEST_ARCHIVE
$oldSdk = $env:AE_MCP_CLIENT_TEST_DIR
try {
    if ($PluginArchive) { $env:AE_MCP_TEST_ARCHIVE = (Get-Item -LiteralPath $PluginArchive).FullName }
    $env:AE_MCP_CLIENT_TEST_DIR = $path
    dotnet test (Join-Path $root 'Test.AssetEditorMCP') -c Release --no-build --no-restore --filter FullyQualifiedName~ExternalMcpClients --logger 'console;verbosity=normal'
    if ($LASTEXITCODE) { throw 'External MCP client integration failed.' }
} finally {
    $env:AE_MCP_TEST_ARCHIVE = $oldArchive
    $env:AE_MCP_CLIENT_TEST_DIR = $oldSdk
}
