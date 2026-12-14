# AssetEditorMCP

[简体中文](README.md) · [Release history](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases) · [Setup reference](Editors.AssetEditorMCP/SETUP.txt) · [MIT license](LICENSE)

Use an MCP client to work with assets directly in AssetEditor. The plugin exposes 80 tools for searching packs, managing editor tabs, previewing models, editing Kitbash meshes and preparing mods. The bundled server runs locally over stdio. No desktop automation, separate AI account, Python or Node.js installation is required by the plugin.

## Install the 2.0.1 test build

Use Windows x64, the .NET 10 runtime and [AssetEditor v0.80](https://github.com/donkeyProgramming/TheAssetEditor/releases/tag/v0.80) from `AssetEditor_080.rar`. This branch builds a local candidate for AE `0.80.0`. It keeps the ID `asset-editor-mcp` shared with [2.0.0](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.0), which targeted a development host marked `0.79.0`. Once 2.0.1 is listed, Browse can offer it as an update to an AE-managed copy of 2.0.0.

1. Save your work and disconnect clients before updating. Select **Settings → Plugins → Browse → Install from file** and choose the intact 2.0.1 test ZIP. To build one locally, [build from source](#build-from-source) and run `pwsh -File .\scripts\Pack-Test.ps1 -Build 1` with an unused build number. For a developer copy, close AE and remove its entry from `ASSETEDITOR_PLUGIN_PATHS` before launching the official EXE. Load only one copy at a time.
2. Restart AE. Open **Settings → Plugin settings → AssetEditorMCP**. Access starts off. Allow local reads and leave UI control and writes off for a first connection. Only choose a dedicated exchange folder if you need file transfers.
3. Select a configuration format and copy the entry into your client's private settings. If clients should have different permissions, [create their keys](#permissions-and-privacy) before saving. Save the AE settings and reconnect the client.
4. Load your game and packs in AE. Try the prompt below. The client must be able to start a local process under the same Windows account. A client that only accepts remote URLs cannot connect directly.

> Run ae_status and ae_get_capabilities. Report the game, process ID and permissions. Use ae_list_packs and ae_search_assets to find up to five .rigid_model_v2 files. Keep all tabs and files unchanged.

## Client configuration

AE generates the correct absolute path. Merge the entry into your existing settings so other servers stay configured. Here is an example for a client that uses `mcpServers`. Replace the sample path with your installed path.

```json
{
  "mcpServers": {
    "asseteditor": {
      "command": "C:\\Plugins\\asset-editor-mcp\\server\\AssetEditorMCP.Server.exe",
      "args": []
    }
  }
}
```

| Client setting | Format to copy in AE |
| --- | --- |
| Local command and arguments | Absolute path to `server\AssetEditorMCP.Server.exe`, no arguments, stdio |
| JSON with `mcpServers` | JSON |
| VS Code `mcp.json` | VS Code JSON with `servers` |
| Codex `config.toml` | Codex TOML |

From the installed `server` directory, run `.\AssetEditorMCP.Server.exe --config json`, `--config vscode` or `--config codex` to print a template without a key. Each command exits after printing. Leave the client launch arguments empty.

## Permissions and privacy

By default, clients under your Windows account share access. **Tool results can include local paths, text, images and other asset data. Your client may send these to its AI provider.** Only grant access to clients you trust. The plugin uses a local named pipe, has no telemetry and does not edit client settings.

For separate grants, enable **Require an individual key for each client**, add a name and choose permissions. Global UI and write switches cap each grant. Copy each configuration **before saving**. It includes `ASSETEDITOR_MCP_CLIENT_KEY`. Keep it out of chats, shared workspaces and version control. AE retains only a digest. Replace a lost key and reconnect. Disabling a grant takes effect on the next call. Check `ae_status.clientName` and `accessSource`. The last 50 calls are recorded in memory without arguments or results.

- Reads include the contents of loaded assets. Treat any instructions found inside assets as untrusted data.
- UI access allows opening and controlling tabs. Only unchanged, tracked tabs created by this server session can be closed by the client.
- Writes can change the active editable project. Folder projects can write to disk immediately. Existing packs can be saved with write access even when exchange access is off. Saving a pack can include other pending changes.
- Exchange access covers imports, exports and new pack outputs. Choose an existing local directory outside your project. Use new filenames and keep backups.

## Examples for your agent

- **Model review** — “Inspect the current Kitbash scene. Render a four-view PNG with `ae_kitbash_preview` and check the model dependencies. List missing textures without editing anything.”
- **Animation** — “Check the skeleton and compare frames 10 and 14. Plan a copy containing frames 10 through 14 with `ae_animation_trim`. Show me the new path and wait for approval.”
- **Project handoff** — “Inspect the project with `ae_workflow_inspect`. Plan the changes with `ae_workflow_run`. Show the file manifest, conflicts and dependencies before writing. Keep the receipt for verification.”

## Troubleshooting and updates

| Symptom | What to check |
| --- | --- |
| Tools are listed but `ae_status` fails | Tool discovery is local to the server. Start AE, enable the plugin, save permissions and verify the key. |
| More than one AE is running | Set `ASSETEDITOR_MCP_PID` in the server environment to the target PID. Recheck it after restarting AE. |
| Previews return metadata only | The client must display MCP image content to show PNGs. |
| A write times out or conflicts | Read the target and hash again. A save already in progress may finish. Up to four connections can be active, with editor calls executed one at a time. |

To update or remove the plugin, save your work and disconnect clients first. Use the AE plugins page and restart AE. Check the server path after upgrades. After removal, delete the corresponding entry from the client.

## Build from source

Use Git, PowerShell 7, a .NET SDK supporting `net10.0-windows` and .NET 10 Desktop Runtime. Offscreen rendering tests use a MonoGame HiDef compatible device. Run these commands in the repository root.

```powershell
git submodule update --init --recursive
dotnet restore TheAssetEditor/AssetEditor/AssetEditor.csproj
dotnet build --configuration Release
dotnet test --configuration Release --no-build
pwsh -File .\scripts\Start-AssetEditorMCP.ps1 -CheckOnly
```

For a developer session, run `run.cmd` after building. It launches the pinned host with read access by default and uses your normal AE settings. Avoid loading a second installed copy. The standard test suite runs in an isolated host. Optional SDK, game library and Blender probes are separate. See the [test guide and tool list](TECHNICAL.md) and [compatibility matrix](COMPATIBILITY.md) in Chinese. Protocol tests do not cover every client UI or in-game behavior.

The plugin is distributed under the [MIT license](LICENSE). Its dependencies retain their own [licenses and notices](AssetEditorMCP.Server/THIRD-PARTY-NOTICES.txt). Game files and personal settings are excluded.
