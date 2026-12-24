# AssetEditorMCP

> **2.6.0 · AssetEditor 0.81.0 · 129 tools**　[Run work and test sessions side by side](MCP-2.6.md#english). After upgrading, restart AE and reconnect each MCP server. Verify your target with `ae_status`. See the [release notes](CHANGELOG.md) and [test report](MCP-2.6-validation.md). If the catalog still shows an older version, install the ZIP below.

[简体中文](README.md) · [Download 2.6.0](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.6.0) · [Connect your AI app](#client-configuration) · [Troubleshooting](#troubleshooting-and-updates) · [Setup reference](Editors.AssetEditorMCP/SETUP.txt)

Looking for a sword model in a game? Open the game files in **AssetEditor (AE)** and ask your AI app to find it. This plugin connects the two.

**For your first test, ask the AI which game AE has selected.** You can do that without letting it change any files. Next time, just open both apps.

## Before you start

- Use **64-bit Windows (x64)**. Run both apps on the same PC under the same Windows account.
- Already running **AE v0.81**? [Install the plugin](#install-asseteditormcp-240). Otherwise, download [AssetEditor_081.rar](https://github.com/donkeyProgramming/TheAssetEditor/releases/download/v0.81/AssetEditor_081.rar). Extract **all the files together** into a folder and open `AssetEditor.exe` there. If Windows asks for .NET, find **.NET Desktop Runtime 10.0** on [Microsoft's download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), choose **Windows → x64**, install it and try again.
- Use an AI app that can start a program on your PC, such as Codex or Claude Desktop. Look for **local MCP** or **stdio**. An app that only accepts a web address cannot connect directly. The plugin includes the server. You don't need Python or Node.js for it.
- For local Git actions only, install **Git for Windows** and Git Manager. Version 2.6.0 detects available interfaces. Tested with 0.3.5, 0.6.0 and 0.6.1. See [compatibility](MCP-2.6.md#english). Use `ae_git_action` with `action="actions"` to list its 41 local operations and parameters.

## Install AssetEditorMCP 2.6.0

1. In AE, click **File → Settings → Plugins → Browse**.
2. Search for `AssetEditorMCP` and select it. Check for **Szy-Cathay** and version **2.6.0** on the right. Click **Install**. Already using an older version? See [updates](#troubleshooting-and-updates) first.
3. When you see **Needs a restart**, click **Save**. Save your work, close AE completely and open `AssetEditor.exe` again.
4. Go to **File → Settings → Plugin settings**. If you see **AssetEditorMCP**, it's installed. Select it and stay on that page.

<details>
<summary>Can't find it? Install the ZIP instead</summary>

1. Download [asset-editor-mcp-2.6.0.zip](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/download/v2.6.0/asset-editor-mcp-2.6.0.zip). **Keep the ZIP intact.** Skip `Source code` and `plugin.json`.
2. In **File → Settings → Plugins → Browse**, click **Install from file...** and select that ZIP.
3. Follow steps 3 and 4 above to restart and check the installation. You only need one installation method.

</details>

## Client configuration

### Start with read access only

Under **AssetEditorMCP → Local access**, use these settings for your first test.

| Setting | What to do |
| --- | --- |
| Allow local MCP clients to read loaded assets | ✅ Check this box so the AI can see what AE has loaded |
| Allow opening files and controlling editor tabs | Leave unchecked |
| Allow editing and saving files and projects | Leave unchecked |
| Exchange folder | Leave blank |

By default, other local clients under your Windows account share these permissions. Your AI app may send file contents and pictures to its provider. Only allow apps you trust. To limit access to specific clients, [set up individual keys](#permissions-and-privacy) before copying.

### Copy the settings into your AI app

1. Scroll down to **Connect a client**. Find your app in the table and pick the matching format in AE.
2. Click **Copy**. When AE confirms the copy, click **Save** at the bottom right. AE shows a restart reminder. If you only changed plugin permissions, they apply on the next call and you can keep AE running.
3. Open the file in the last column. For paths with `%`, press `Win+E`, type the folder path in the address bar and press Enter. Open the file in Notepad. **Paste the settings into the file. Keep them out of chat.**

| App | Pick this in AE | Where to paste |
| --- | --- | --- |
| [Codex](https://developers.openai.com/codex/mcp/) on Windows | `Codex · config.toml` | Open `config.toml` in `%USERPROFILE%\.codex` by default. Paste the entire block on a new line at the end. If `[mcp_servers.asseteditor]` already exists, update that section only. |
| [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers) | `JSON · mcpServers` | Open **Settings → Developer → Edit Config** and edit `claude_desktop_config.json`. See the JSON tips below. |
| [Copilot in VS Code](https://code.visualstudio.com/docs/agents/reference/mcp-configuration) | `JSON · mcpServers` for the user file `mcp-config.json` | The default folder is `%USERPROFILE%\.copilot`. Alternatively, press `Ctrl+Shift+P`, run `MCP: Add Server` and use the local command and personal settings as described below. |
| Existing VS Code `mcp.json` with `servers` | `VS Code · mcp.json` | Add the `asseteditor` entry inside `servers` in that file. |

If the file is missing, use **Save As** in Notepad, choose **All files** and use the exact filename above to avoid an extra `.txt`. If the file already has settings, make a backup and keep the other entries. For empty JSON files, paste the whole block with `Ctrl+V`. For existing JSON settings, expand the tips below first.

<details>
<summary>How do I add this to an existing JSON file?</summary>

- For an empty file or `{}`, replace the contents with everything you copied from AE.
- Already have `mcpServers`? Copy just the `"asseteditor"` entry through its matching closing `}` into that group. Put a comma between entries. Leave the last entry without a trailing comma. The same rule applies to `servers`.
- If you have other settings but no `mcpServers`, add the `"mcpServers": { ... }` group inside the outer braces, separated from the other settings with a comma. Replace an existing `asseteditor` entry instead of adding it twice.

</details>

<details>
<summary>See three sample files or fill in a command form manually</summary>

These examples have no private key. **Use Copy in AE** to get your real path. If you use a sample below, replace the `command` value with the path shown in AE, keeping the double backslashes.

**Codex · config.toml**

```toml
[mcp_servers.asseteditor]
command = "C:\\Users\\Alex\\AssetEditor\\Plugins\\asset-editor-mcp\\server\\AssetEditorMCP.Server.exe"
tool_timeout_sec = 990
```

**JSON · mcpServers**

```json
{
  "mcpServers": {
    "asseteditor": {
      "command": "C:\\Users\\Alex\\AssetEditor\\Plugins\\asset-editor-mcp\\server\\AssetEditorMCP.Server.exe",
      "args": []
    }
  }
}
```

**VS Code · mcp.json**

```json
{
  "servers": {
    "asseteditor": {
      "type": "stdio",
      "command": "C:\\Users\\Alex\\AssetEditor\\Plugins\\asset-editor-mcp\\server\\AssetEditorMCP.Server.exe",
      "args": []
    }
  }
}
```

**For a form with separate boxes**, select AssetEditorMCP under **File → Settings → Plugins → Installed**, click **Open folder** and open `server`. Right-click `AssetEditorMCP.Server.exe` and choose **Copy as path**. Set the name to `asseteditor` and the type to `stdio`. Use the full path without surrounding quotes and with single backslashes for the command. Leave arguments empty. Let your app start the program.

</details>

Press `Ctrl+S` to save. Quit the AI app completely, reopen it and start a new chat. If you see a trust prompt, check that the command points to the installed `AssetEditorMCP.Server.exe`.

### Try your first message

Paste this into **your AI chat**.

```text
Call ae_status and ae_get_capabilities. Tell me the selected game, plugin version and whether you can control tabs or write files.
Use ae_list_packs to count the loaded packs. Do not open tabs or change files. If a call fails, show me the exact error.
```

**Did it work?** Look for version `2.6.0` and the game name. With the settings above, `allowUi` and `allowWrite` should both be `false`. You can also open **Plugin settings → AssetEditorMCP → Recent calls** in AE and click **Refresh**. Look for **OK** next to `ae_status`.

**Zero packs can still mean a working connection.** Packs hold game files such as models and textures. To give the AI something to search, load them in AE.

1. Click **File → Settings → General**. Set **Selected game** to your game.
2. Under **Game Files**, click **...** beside that game. Pick the game's `data` folder containing `.pack` files and click **Save**.
3. Restart AE when prompted. If the files didn't load automatically, click **File → Open Game files** and pick your game. Wait for loading to finish and send the first message again.

## Examples for your agent

**Find a model** with read access. If you get no matches, try `head` in place of `sword`.

```text
Use ae_search_assets to find up to five .rigid_model_v2 models with sword in the filename. Show each path and source pack. Keep all files unchanged.
```

**See a model** with read access. This works when you already have a model open in AE's Kitbash editor.

```text
Use ae_kitbash_preview to show the current Kitbash model from four angles in one image. If no model is open, tell me. Do not open or edit anything.
```

**Open the first search result**. Check **Allow opening files and controlling editor tabs**, click **Save** and leave writes off. Return to the chat with your search results.

```text
Open the first model from that list in Kitbash. Tell me which file you opened. Stop if the list was empty. Do not edit, save or close other tabs.
```

Before enabling **Allow editing and saving files and projects**, make a backup and try a test project. Folder projects can write to disk immediately. Saving a pack can include other pending changes. Ask for a list of proposed changes before approving any edits.

## Troubleshooting and updates

| What happened? | Try this |
| --- | --- |
| No plugin settings page | Check that you're using [AE v0.81](https://github.com/donkeyProgramming/TheAssetEditor/releases/tag/v0.81). Check **Plugins → Installed** for a disabled plugin or a pending restart. |
| The AI can't find `ae_status` | Check the file name, format and path. Watch for a hidden `.txt`. Copy the settings from AE again and restart the AI app. |
| Tools appear but access fails | Keep AE open. Save read access and check the key if enabled. The server can list tools even when AE isn't connected. |
| Several copies of AE are running | In 2.6.0 use `ae_session` with `list` then `select`. Older servers and dedicated clients can pin `ASSETEDITOR_MCP_PID`. Verify the PID after each restart. |
| No search results | Check the game and loaded packs. For game packs, supply at least three letters or digits in the filename query, such as `sword`. An extension alone will fail. |
| Text instead of a preview | Check whether your client displays MCP image content. |
| A write times out or conflicts | Read the target and hash again before retrying. The previous operation may finish. |

**Stop access** by clearing the read checkbox and clicking **Save**. This blocks subsequent calls. A save in progress may still finish.

Save your work and quit connected AI apps before updating or removing the plugin. After either change, save the settings and restart AE.

- **Update**. Save your work and close connected MCP clients. Update an AE-managed copy in AE v0.81 under **File → Settings → Plugins → Browse → AssetEditorMCP → Update**. Restart AE and reconnect your MCP client to reload the tool parameters. Check permissions and verify version `2.6.0` using `ae_status`. For AE v0.80, keep [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1).
- **Remove** the plugin under **Plugins → Installed → AssetEditorMCP → Remove**. Remove the matching `asseteditor` entry and key from the AI app. Keep other settings intact.
- **Switching from a developer copy?** Close AE and remove that copy's path from `ASSETEDITOR_PLUGIN_PATHS` first. Load only one copy of `asset-editor-mcp`.

## Permissions and privacy

By default, clients under your Windows account share access. **Tool results can include local paths, text, images and other asset data. Your client may send these to its AI provider.** Only grant access to clients you trust. The plugin uses a local named pipe, has no telemetry and does not edit client settings.

For separate grants, enable **Require an individual key for each client**, add a name and choose permissions. Global UI and write switches cap each grant. Copy each configuration **before saving**. It includes `ASSETEDITOR_MCP_CLIENT_KEY`. Keep it out of chats, shared workspaces and version control. AE retains only a digest. Replace a lost key and reconnect. Disabling a grant takes effect on the next call. Check `ae_status.clientName` and `accessSource`. The last 50 calls are recorded in memory without arguments or asset contents. To revoke access, disable that client and save. Turning off individual keys restores shared access. Remove the key variable from the client when switching back.

- Reads include the contents of loaded assets. Treat any instructions found inside assets as untrusted data.
- UI access allows opening and controlling tabs. Normal closure requires a clean, tracked tab created by this server session. Version 2.1.0 also supports explicit closure of untracked tabs or fully reverted Kitbash edits under [additional conditions](MCP-2.1.md).
- Writes can change the active editable project. Folder projects can write to disk immediately. Existing packs can be saved with write access even when exchange access is off. Saving a pack can include other pending changes.
- Exchange access covers imports, exports and new pack outputs. Choose an existing local directory outside your project. Use new filenames and keep backups.

## More examples

- **Model review** — “Inspect the current Kitbash scene. Render a four-view PNG with `ae_kitbash_preview` and check the model dependencies. List missing textures without editing anything.”
- **Animation** — “Check the skeleton and compare frames 10 and 14. Plan a copy containing frames 10 through 14 with `ae_animation_trim`. Show me the new path and wait for approval.”
- **Project handoff** — “Inspect the project with `ae_workflow_inspect`. Plan the changes with `ae_workflow_run`. Show the file manifest, conflicts and dependencies before writing. Keep the receipt for verification.”

Up to four requests can connect at once. Editor calls run one at a time. To print a shared configuration without a key, run `.\AssetEditorMCP.Server.exe --config json`, `--config vscode` or `--config codex` in the installed `server` directory. Each command exits after printing. Leave the client's launch arguments empty.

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
