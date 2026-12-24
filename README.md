# AssetEditorMCP

> **2.6.0 · AssetEditor 0.81.0 · 129 个工具**　现在可以让[一个会话工作，另一个会话测试](MCP-2.6.md)。升级后完整重启 AE，重连各自的 MCP 服务，再用 `ae_status` 核对实例。见[更新说明](CHANGELOG.md)和[实测范围](MCP-2.6-validation.md)。如果市场仍显示旧版，请使用下方的 ZIP 安装步骤。

[English](README.en.md) · [下载 2.6.0](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.6.0) · [连接说明](#在-ae-中连接智能体) · [常见问题](#常见问题) · [更多用法](#可直接交给智能体的任务) · [工具清单](TECHNICAL.md)

想知道游戏里某件盔甲的模型放在哪儿？装好这个插件，就能直接问 AI。**AssetEditor（下面简称 AE）负责打开游戏文件，AI 负责听你的要求，插件把它们连起来。**

第一次先试一件小事，**让 AI 报出 AE 里选的游戏，不改任何文件**。以后每次用，打开 AE 和 AI 软件就行，不用重新安装。

## 开始前

- 用 **64 位 Windows（x64）**。在同一台电脑、同一个 Windows 账户下运行 AE 和 AI 软件。
- 已经能打开 **AE v0.81**？直接去[装插件](#第一步-装插件)。还没装的话，下载 [AssetEditor_081.rar](https://github.com/donkeyProgramming/TheAssetEditor/releases/download/v0.81/AssetEditor_081.rar)，把里面的文件**全部解压到同一个文件夹**，打开里面的 `AssetEditor.exe`。如果提示缺少 .NET，去[微软下载页](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)找到 **.NET Desktop Runtime 10.0**，点 **Windows → x64**，安装后再打开 AE。
- 准备一个能在本机启动程序的 AI 软件，例如 Codex 或 Claude Desktop。这个功能叫 **本地 MCP（stdio）**。如果添加工具时只能填网址，就不能直接连接。插件自带连接程序，无需另装 Python 或 Node.js。
- 如需通过 AI 管理本地 Git，请安装 **Git for Windows** 和 Git Manager。2.6.0 按接口识别功能，已验证 0.3.5、0.6.0 和 0.6.1。参见[41 个本地动作](MCP-2.4.md)和[升级说明](MCP-2.6.md#git-manager)。其他工具不依赖 Git Manager。

## 第一步 装插件

如果 AE 是英文界面，点 **File → Settings → General**，在 **Selected language** 里选中文，点 **Save**，按提示重启。

1. 在 AE 左上角点 **文件 → 设置 → 插件 → 浏览**。
2. 在搜索框输入 `AssetEditorMCP`，点一下搜到的插件。在右边核对作者 **Szy-Cathay** 和版本 **2.6.0**，点 **安装**。已安装旧版的用户请先看[升级说明](#升级和移除)。
3. 看到 **需要重启** 后，点 **保存**。保存手头的工作，完全退出 AE，再打开 `AssetEditor.exe`。
4. 点 **文件 → 设置 → 插件设置**。能看到 **AssetEditorMCP** 就装好了。点它，留在这一页。

<details>
<summary>搜不到插件？点这里看怎样用 ZIP 安装</summary>

1. 下载 [asset-editor-mcp-2.6.0.zip](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/download/v2.6.0/asset-editor-mcp-2.6.0.zip)。保留整个 ZIP，**不要解压**。下载页里的 `Source code` 和 `plugin.json` 都不用选。
2. 回到 AE 的 **文件 → 设置 → 插件 → 浏览**，点 **从文件安装...**，选刚下载的 ZIP。
3. 按上面第 3、4 小步重启并检查。两种安装方法选一种就够了。

</details>

## 在 AE 中连接智能体

### 第二步 先让 AI 只能看

在 **AssetEditorMCP → 本机访问权限** 下，第一次照这样选。

| 页面上的选项 | 第一次怎么选 |
| --- | --- |
| 允许本机 MCP 客户端读取已加载的资产 | ✅ 勾选，让 AI 看见 AE 已打开的内容 |
| 允许打开文件和控制编辑器标签页 | 不勾选 |
| 允许编辑并保存文件和工程 | 不勾选 |
| 交换目录 | 留空 |

默认情况下，同一 Windows 账户下的其他本机 MCP 客户端也能使用这些权限。AI 软件可能把读到的文件内容或图片发给服务商。只给可信的软件授权。如果只想让指定的软件连接，先[给它单独配一把密钥](#为不同智能体分别授权)。

### 第三步 把连接信息交给 AI 软件

1. 往下找到 **连接客户端**。在下表中只看自己用的那一行，选好格式。
2. 点 **复制配置**，等页面提示已复制，再点右下角的 **保存**。AE 会提示重启。只改插件权限时，下一次调用就会生效，可以让 AE 保持打开。
3. 按表格右栏找到设置文件。遇到带 `%` 的路径，按 `Win+E`，在窗口上方的地址栏输入路径，按回车。用记事本打开文件，按表格提示粘贴。**别把配置发到聊天框。**

| 你用的软件 | 在 AE 里选 | 在哪里粘贴 |
| --- | --- | --- |
| [Codex](https://developers.openai.com/codex/mcp/)（Windows 本机） | `Codex · config.toml` | 默认打开 `%USERPROFILE%\.codex` 里的 `config.toml`。在文件末尾另起一行，贴上整段。已有 `[mcp_servers.asseteditor]` 就更新原来那一段，别加第二份。 |
| [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers) | `JSON · mcpServers` | 点 **Settings → Developer → Edit Config**，打开 `claude_desktop_config.json`。按下面的 JSON 提示粘贴。 |
| [VS Code 的 Copilot](https://code.visualstudio.com/docs/agents/reference/mcp-configuration) | 用户文件 `mcp-config.json` 用 `JSON · mcpServers` | 默认在 `%USERPROFILE%\.copilot` 里。也可以按 `Ctrl+Shift+P`，运行 `MCP: Add Server`，选本地命令和个人配置，按下方说明填。 |
| 已经在用 VS Code 的 `mcp.json`，里面写着 `servers` | `VS Code · mcp.json` | 打开原来的 `mcp.json`，把 `asseteditor` 加进 `servers`。 |

**如果文件还不存在**，新建一个记事本文档，按 `Ctrl+V` 粘贴。在对应文件夹里另存为表里的文件名，保存类型选“所有文件”，避免多出 `.txt`。如果已经有内容，先留一份备份，保留原有设置和其他工具。已有 JSON 配置请先展开下面的说明。

<details>
<summary>JSON 文件里已经有内容，怎么加进去？</summary>

- 空文件或只有 `{}` 时，直接用 AE 复制的整段替换。
- 已有 `mcpServers` 时，只复制里面从 `"asseteditor"` 开始到它配对的 `}` 为止的部分，放进原来的 `mcpServers` 里。两个工具之间加一个英文逗号，最后一项后面不加。`servers` 的写法相同。
- 只有其他设置时，把 `"mcpServers": { ... }` 这一项放在最外层的 `{ }` 里面，与原来的设置用英文逗号隔开。已经有 `asseteditor` 时只替换那一项。

</details>

<details>
<summary>想核对配置长什么样？这里有三个例子和手动填法</summary>

以下是没有密钥的示例。**优先用 AE 的“复制配置”**，它会自动填好你电脑上的位置。手动照抄时，把 `command` 的值换成 AE 生成的那一行里的完整路径，保留双反斜杠。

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

**如果软件让你逐格填写**，在 AE 的 **文件 → 设置 → 插件 → 已安装** 里选中 AssetEditorMCP，点 **打开文件夹**，进入 `server`。右键点 `AssetEditorMCP.Server.exe`，选择“复制文件地址”。名称填 `asseteditor`，类型选 `stdio`，命令填刚复制的完整路径（去掉首尾引号，用单反斜杠），参数留空。让 AI 软件启动它，不用双击。

</details>

按 `Ctrl+S` 保存文件。完全退出 AI 软件再打开，开一个新对话。若提示是否信任这个工具，先核对它指向刚安装的 `AssetEditorMCP.Server.exe`。

### 第四步 试一句话

**现在才打开 AI 的聊天框。** 复制下面这段发给它。

```text
请实际调用 ae_status 和 ae_get_capabilities，告诉我 AE 当前选了哪个游戏、插件版本是多少、能不能控制界面或写文件。
再用 ae_list_packs 告诉我加载了几个游戏资源包。只查看，不打开标签，不改文件。调用失败就告诉我报错原文。
```

**怎样知道接通了？** AI 能读出版本 `2.6.0` 和游戏名。按上面的设置，`allowUi` 和 `allowWrite` 都是 `false`。也可以回到 AE 的 **插件设置 → AssetEditorMCP → 最近调用**，点 **刷新**，看看 `ae_status` 旁边是否写着 **成功**。

**显示 0 个包也可能已经接通。** Pack 是用来装模型、贴图等游戏文件的包。要让 AI 找东西，先让 AE 打开这些包。

1. 在 AE 点 **文件 → 设置 → 常规**，在 **选择游戏** 里选好游戏。
2. 找到 **游戏 data 目录**，点对应游戏那行的 **...**，选游戏安装目录下装有 `.pack` 文件的 `data` 文件夹，点 **保存**。
3. 按提示重启 AE。如果还没自动加载，点 **文件 → 打开游戏 Pack**，再点你的游戏。等加载完成，再发一次上面的话。

## 接通了可以做什么

下面每次挑一句发给 AI。前两句只要读取权限就够了。

**找模型**。先试试找名字里带 `sword`（剑）的文件。没找到可以换成 `head`（头）。

```text
在已加载的包里，用 ae_search_assets 搜索文件名包含 sword 的 .rigid_model_v2 模型，最多列 5 个。告诉我文件路径和来自哪个包，不改文件。
```

**看模型**。如果你已经在 AE 的 Kitbash 模型编辑器里打开了一个模型，可以这样问。

```text
用 ae_kitbash_preview 给我看当前 Kitbash 模型的四个角度，放在一张图里。没有打开的模型就告诉我，不要自己打开或修改文件。
```

**让 AI 打开刚找到的模型**。先勾选 **允许打开文件和控制编辑器标签页**，点 **保存**，写入仍然关着。回到找模型的那段对话。

```text
把刚才列表里的第一个模型用 Kitbash 打开，告诉我打开的是哪个文件。没有结果就停下。不要编辑、保存或关闭其他标签。
```

**准备改文件时**，先备份，在测试工程里试。勾选 **允许编辑并保存文件和工程** 后，文件夹工程的改动可能立刻写到电脑上。保存普通 Pack 时，同一个包里其他待保存的改动也可能一起保存。建议先让 AI 列出会改哪些文件，确认后再动手。

**需要导入或导出时**，先在电脑上新建一个专用文件夹，把完整路径填到 **交换目录** 并保存。导出时用新文件名。这个目录只管文件交换，不能阻止有写入权限的 AI 修改当前工程。

## 常见问题

| 遇到什么 | 先这样做 |
| --- | --- |
| 没有“插件设置”或找不到 AssetEditorMCP | 确认打开的是 [AE v0.81](https://github.com/donkeyProgramming/TheAssetEditor/releases/tag/v0.81)。在 **插件 → 已安装** 检查插件是否启用。若显示“需要重启”，退出 AE 再打开。 |
| AI 找不到 `ae_status` | 检查文件名和配置格式，确认没多出 `.txt`。回 AE 重新复制配置，检查路径，再重启 AI 软件。 |
| 有工具，但连接失败或拒绝访问 | 开着 AE，检查读取权限是否勾选并保存。启用独立密钥后要用对应配置。只看到工具清单还不能证明连上了 AE。 |
| 提示有多个 AE | 在 2.6.0 中用 `ae_session` 的 `list` 和 `select` 指定目标。旧版或固定用途的客户端可在 MCP 服务环境设置 `ASSETEDITOR_MCP_PID`，重启后重新核对。 |
| 能读版本，却搜不到模型 | 检查游戏和资源包。搜游戏包要在**文件名**里给出至少 3 个字母或数字，例如 `sword`。只填扩展名会报错。 |
| 预览只有文字 | 确认 AI 软件能显示 MCP 返回的 PNG 图片。 |
| 写入超时或冲突 | 先别再点保存。上一次操作可能已经完成，让 AI 重新读取目标文件和摘要，再检查差异。 |

**随时停止访问**。取消勾选读取权限并保存，后续调用就会被拒绝。已经开始的保存可能继续完成。

## 升级和移除

先保存工作，退出连接 AE 的 AI 软件。在 **文件 → 设置 → 插件** 里操作，完成后保存设置并重启 AE。

- **升级**。先保存工作，退出已连接的 MCP 客户端。在 AE v0.81 的 **浏览** 里找到 AssetEditorMCP，点 **更新**。重启 AE，再重启或重新连接 AI 客户端，检查 `ae_status` 返回的版本为 `2.6.0`，并核对授权。若客户端仍缺少新版参数，请刷新工具清单。AE v0.80 用户可继续使用 [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1)。
- **移除**。在 **已安装** 里选中插件，点 **移除**。再从 AI 软件的配置中删掉 `asseteditor` 对应的条目和密钥，保留其他设置。
- **以前用过开发版**。关闭 AE，先从 `ASSETEDITOR_PLUGIN_PATHS` 中移除旧版对应路径，避免同时加载两份 `asset-editor-mcp`。

---

**到这里就可以日常使用了。** 想继续学，可以看[更多对话示例](#可直接交给智能体的任务)、[模型预览](#kitbash-编辑和模型预览)、[客户端兼容性](COMPATIBILITY.md)和[完整工具清单](TECHNICAL.md)。插件使用 [MIT 许可证](LICENSE)，另见[第三方库声明](AssetEditorMCP.Server/THIRD-PARTY-NOTICES.txt)。

## 为不同智能体分别授权

1. 在 AE 插件设置中勾选 **要求每个客户端使用独立密钥**。添加名称，例如“资产查询”或“模型编辑”。新客户端默认只读。按需要勾选界面控制、写入和交换目录。每个客户端的界面和写入权限还受页面上方总开关限制。
2. 选好格式，**先复制每个客户端各自的配置，再保存设置**。密钥在启动服务的 `ASSETEDITOR_MCP_CLIENT_KEY` 环境变量中。只放入客户端的私人配置或受保护的环境变量，勿粘贴到聊天、共享工作区或仓库。AE 只保存摘要。重新打开设置后如需生成配置，选择客户端并重新生成密钥，替换旧配置再重连。
3. 连接后检查 `ae_status.clientName` 和 `accessSource`，独立模式应返回 `client`。用 `ae_get_capabilities` 核对可调用工具。在“最近调用”中可查看当前 AE 进程最近 50 条调用的时间、名称、工具、结果和用时。这里不保留参数和资产内容。
4. 取消单个客户端的“启用”、移除客户端或换钥并保存，旧密钥下一次调用就会被拒绝。完全关闭独立模式会恢复共享权限，使用共享模式时须移除客户端的密钥变量。密钥可被复制，客户端名称是本地授权标签，不能证明具体软件或账号身份。

独立模式下，加载参考包、导入导出文件和向交换目录生成新 Pack 还需要交换目录授权。该授权仅约束交换目录。允许写入的客户端仍能修改选中的工程，文件夹工程可能直接写盘。详见[权限与测试](TECHNICAL.md#客户端与安装回归)。

## 在本机试用

以下是开发者用源码测试的步骤。**从插件市场或 ZIP 安装的用户无需运行 `run.cmd`。**

多个智能体可连接同一个 AE。每个实例最多同时收发 4 个请求，编辑器操作依次执行。修改同一文件前先读取当前摘要，提交时携带预期摘要。冲突或超时后先重新读取目标。

如需单独生成不含密钥的配置，在插件的 `server` 目录运行以下任一命令。`--config` 打印后就退出，客户端的启动参数请留空。

```powershell
.\AssetEditorMCP.Server.exe --config json
.\AssetEditorMCP.Server.exe --config vscode
.\AssetEditorMCP.Server.exe --config codex
```

已构建的工作区可直接使用。首次获取源码时，先按[构建说明](TECHNICAL.md#从源码构建)准备子模块和宿主。

1. 保存已有工作，关闭正在使用的 AE。双击项目根目录的 `run.cmd` 可用默认只读模式启动仓库内的 AE。启动器使用 PowerShell 7，只给新进程设置插件路径和权限。AE 仍然读取当前账户的设置和已安装插件，有待处理的安装或移除时启动器会停止。
2. 在支持 stdio 的 MCP 客户端中，把命令指向 `DevPlugins\asset-editor-mcp\server\AssetEditorMCP.Server.exe` 的绝对路径，无需额外参数。由客户端负责启动该程序。这个程序可以先于 AE 启动。
3. 确认 AE 已加载目标游戏和需要查询的 Pack。让智能体先运行 `ae_status`、`ae_list_packs`，确认游戏、进程、可编辑目标与权限。

开发启动器的 `-CheckOnly` 默认输出通用 JSON。`-ClientFormat` 还可指定 `vscode` 或 `codex`。

```powershell
pwsh -File .\scripts\Start-AssetEditorMCP.ps1 -CheckOnly
```

2.6.0 的标准安装默认选择唯一的工作实例。多个候选需要明确选择。2.5.0 及更早的服务遇到多个实例会要求提供 `ASSETEDITOR_MCP_PID`。见[多会话说明](MCP-2.6.md)。

## 选择本次会话权限

以下选项仅用于开发启动器。共享模式下它覆盖设置页权限，默认只读。独立模式下它仍要求已启用的客户端密钥，界面和写入必须同时通过总开关、客户端授权和启动参数检查。交换目录采用启动器指定的路径。使用正常启动的 AE 修改授权。

| 入口 | 允许的操作 |
| --- | --- |
| `.\run.cmd` | 查询资产、VMD 组合和模型依赖，借用已有 Kitbash 标签预览模型、变体和动作帧 |
| `.\run.cmd -AllowUI` | 另可加载只读参考 Pack、打开资产或空白编辑器、切换和有条件地关闭标签、选择网格 |
| `.\run.cmd -AllowWrite` | 另可新建 Pack、写入、复制、编辑 VMD 副本、另存试穿组合、转换贴图、静态 GLB 互通、原始文件导入导出和保存 |
| `.\run.cmd -AllowUI -AllowWrite` | 以上全部操作，另可导入参考、复制、变换、合并网格、编辑顶点和面、修改和同步材质、生成 LOD、撤销、重做和另存模型 |

- **普通 Pack** 的改动先进入内存。AE 自身必须启用直接编辑 Pack。`ae_save_pack` 要求 `confirm=true`，会保存这个 Pack 中的全部待保存修改。已打开的磁盘 Pack 省略 `fileName` 时原位保存，首次保存请求 AE 的 `.pack1` 备份。2.1.0 中传入新的 `fileName` 可另存独立副本，原包仍保留待保存修改。
- **文件夹工程** 的单文件写入直接落盘。`ae_save_pack` 会在交换目录生成一个新的 Pack，遵循工程自身的打包排除规则。无自动 Git 操作。
- **交换目录** 可在插件设置中指定。没有配置时，具有写入和交换权限的客户端可确认 `ae_exchange_prepare`，创建仅当前连接使用的临时目录。开发启动脚本默认使用 `.local\Exchange`。原始导入、导出、只读加载和新 Pack 输出只接受该目录下的单个文件名，输出须使用新名称。可用 `-ExchangeFolder` 指定独立本地目录。
- **覆盖保护** 只允许修改当前游戏已选中的可编辑目标。替换文件前先读出目标 SHA-256。文件在编辑器里打开、哈希过期或磁盘上检测到冲突时，先在 AE 里检查。写入工具不会自动关闭标签或代为保存标签内的编辑。
- 资产内容可能包含不可信文本。智能体应把它当作数据处理。断线或超时后先重查状态，已经开始的宿主操作可能完成。

## 查询和控制编辑器

1. 先用 `ae_get_capabilities` 查看本次授权。`tools[].permitted` 只表示权限足够，实际调用还需满足文件、工程或标签条件。用 `ae_list_editors` 查找 ID 和当前界面语言下的名称。已禁用或未加载的编辑器不会出现在列表中。
2. 以文本编辑器为例，调用 `ae_editor_capabilities`，参数为 `{"editorId":"XML_Editor"}`。`canOpenWithoutFile` 为真时，给 `ae_open_editor` 传入相同参数即可新建一个标签。此操作每次都会新建。打开已有文件时，用 `ae_asset_info` 核对候选，再给 `ae_open_asset` 传入 `packId`、`path` 和 `editorId`。已有同一文件的同类标签时，AE 可能复用它。
3. 将返回的 `tabId` 传给 `ae_editor_state`。可检查打开的文件、是否选中、是否有改动、是否可关闭。需要导入时可一并传入 `packId` 和 `path` 试查 `canImport`，不会真的导入。导入操作还要获得界面和写入授权。
4. 普通关闭只在确认要关闭且 `canClose=true` 时，调用 `ae_close_tab` 并传入 `tabId` 和 `confirm=true`。它只关闭当前 stdio 服务进程新建、文件未换且 AE 明确报告无未保存修改的标签。用户原有标签、其他客户端创建的标签和重连前的标签都保留。`closeBlockReason` 说明无法关闭的原因。`tracksChanges=false` 表示 AE 不提供改动状态。2.1.0 对未报告改动的标签和已撤销全部操作的 Kitbash 标签增加了[单独的关闭条件](MCP-2.1.md#从旧版切换)。

当前开发宿主的 22 个编辑器均已在隔离宿主验证打开入口。各编辑器的具体操作范围见[覆盖表](COMPATIBILITY.md#ae-编辑器覆盖表)。

## Kitbash 编辑和模型预览

预览已有标签只需读取权限。客户端需要支持 MCP 图片内容才能显示 PNG。预览由 AE 的渲染器生成，不会截取桌面，也不会移动用户的相机。

1. 在独立测试工程中操作。若要让 AI 打开和编辑模型，在插件设置里允许界面控制和写入（开发启动器可用 `.\run.cmd -AllowUI -AllowWrite`）。打开模型后用 `ae_list_tabs` 和 `ae_kitbash_scene` 确认当前标签、网格 ID、LOD 和可编辑状态。
2. 用 `ae_kitbash_preview` 获取初始图。保留返回的 `center`、`distance`、`yaw` 和 `pitch`，下次用相同参数并将 `size` 设为上次返回的 `width`，即可对比同机位画面。
3. 通过 `ae_import_into_tab` 导入的参考保持只读。用 `ae_kitbash_copy` 把所需网格复制到现有可编辑 LOD，后续使用返回的新 ID。原参考仍在场景中，设置 `includeReferences=false` 可单独查看编辑结果。
4. 用 `ae_kitbash_select` 高亮部件，再给 `ae_kitbash_transform` 传入明确的网格 ID。不同材质的部件可以一起变换。需要将兼容网格合为一个时，才调用 `ae_kitbash_merge`。
5. 用 `ae_kitbash_material` 查看单个网格的贴图槽和参数。给 `ae_kitbash_set_material` 传入 `tabId`、`nodeIds` 以及要改的属性，例如 `"textures": {"BaseColour": "variantmeshes/my_mod/skin.dds"}` 或 `"useAlpha": true`。贴图须已加载。发光材质还支持强度和 RGB 颜色。
6. 将编辑返回的 `undoId` 连同 `tabId` 交给 `ae_kitbash_undo` 逐步撤销。重做时用 `ae_kitbash_redo`，沿用对应的 `undoId`。两者都要求同一服务会话、当前标签和正确的历史顺序。在 AE 手动撤销后，请使用 AE 原生重做。AE 撤销后可能仍显示未保存标记。

## 跨编辑器制作一个 Mod

例如，要把一个复合场景的时长改为 8 秒，同时让预制件副本引用新场景，可以让智能体按下面的顺序做。

1. 用 `ae_status` 核对当前工程和权限。用 `ae_bmd_inspect` 配合 `kind="csc"` 选中引用，记录它的 `index`。再用 `ae_csc_inspect` 查看场景时长和轨道，分别记录两份来源的 `sourceSha256`。
2. 向 `ae_workflow_run` 发送下方参数。替换示例中的包 ID、路径、索引和源摘要。所有输入都来自已加载的 Pack。`link_csc` 专门将原有引用改指向同一批次生成的 CSC。预检不会写入。

```json
{
  "targetPackId": "<当前工程 ID>",
  "steps": [
    {
      "tool": "ae_csc_edit",
      "packId": "<场景源包 ID>",
      "path": "scenes/source.csc",
      "sourceSha256": "<场景源摘要>",
      "targetPath": "scenes/my_mod.csc",
      "options": { "duration": 8 }
    },
    {
      "tool": "link_csc",
      "packId": "<预制件源包 ID>",
      "path": "prefabs/source.bmd",
      "sourceSha256": "<预制件源摘要>",
      "targetPath": "prefabs/my_mod.bmd",
      "options": { "index": 0, "scenePath": "scenes/my_mod.csc" }
    }
  ]
}
```

3. 核对 `steps`、`items` 和 `receipt`。确认 `canApply=true` 后，使用相同参数加 `confirm=true` 和 `expectedSha256=planSha256` 执行。文件夹工程会立即落盘，普通 Pack 还需保存。完成后核对 `state="complete"`，再用 `ae_bmd_inspect` 回读引用。
4. 批量写入可能中断。用 `ae_project_verify` 核查预检时的清单。重新提交原步骤并带上 `resumeSha256=manifestSha256`，相同内容会跳过，冲突不会覆盖。核对新计划后再确认。超时也按此流程检查。
5. 需要打包时，用 `ae_workflow_inspect` 取得**整个工程**的清单并检查模型依赖。核对本次步骤之外的文件、`ready` 和 `unsavedTabs`。使用完整 `receipt`、`packId` 和新的 `fileName` 调用 `ae_workflow_build`，按该工具返回的计划摘要另行确认。须有写入和交换目录权限。支持普通 Pack 和文件夹工程。2.1.0 支持对已保存的普通 Pack 创建独立副本。宿主重新打开输出逐项核验，并返回归档 SHA-256。

每批至少一步，目标路径须唯一。除 `link_csc` 外，可选 `ae_texture_convert`、`ae_animation_trim`、`ae_bmd_move`、`ae_csc_edit`、`ae_vfx_edit`、`ae_audio_convert`、`ae_soundbank_extract` 和 `ae_copy_asset`。各步 `options` 只填对应工具的操作参数，不含源、目标、摘要或确认参数。复制和贴图转换可省略 `options`。其他步骤不会自动改写资源引用。工具只构建本地文件，不会安装到游戏或上传。

## 检查和转换音频

用 `ae_audio_inspect` 检查短音频。返回声道数、采样率、实际解码帧数、秒数、归一化峰值、均方根和 32 段峰值包络，不使用系统扬声器。支持 8 至 48 kHz 单声道或双声道的 PCM16 WAV 和 Wwise Vorbis V132 WEM，单长度受解码格式和可用内存限制。

用 `ae_audio_convert` 生成新 WAV 或 WEM，传入源文件 `sourceSha256` 和目标路径。`startFrame` 从 0 开始，`endFrame` 不含结束帧，每个采样帧含所有声道。`gainDb` 取 -60 至 +12，计算后超出 PCM 范围会拒绝。生成 WEM 需要 44.1 或 48 kHz 输入，属于有损编码，不重采样。转换不保留循环、标记和其他附加元数据。

用 `ae_soundbank_inspect` 分页查看 BNK 中的 HIRC 对象和 DIDX 媒体，可用数字 `id` 精确查询。`ae_soundbank_extract` 只提取唯一且可解码的完整短 WEM，原样复制编码数据。只含事件、外部引用或预加载片段的库可能没有可提取媒体。

转换和提取都先检查计划，再传 `confirm=true` 和 `expectedSha256=planSha256`。可用 `ae_export_asset` 将 WAV 副本导出到交换目录试听。写入音频副本不会自动改游戏事件或声音库。

## 调整场景和预制件

用 `ae_bmd_inspect` 读取 `.bmd` 或 AE 识别的地图 `.bin`。可按 `kind` 查询道具、子预制件、特效、复合场景、点光源、聚光灯和声音。`total` 只统计这些类别中符合条件的对象。用同一次查询得到的 `sourceSha256`、`kind` 和组内 `index` 调用 `ae_bmd_move`。`position` 是文件中存储的绝对三维坐标，保留旋转和缩放。声音对象仅供查看。

用 `ae_get_capabilities` 核对 `cscPluginLoaded`，再用 `ae_csc_inspect` 查看复合场景元素、父级和时段。`ae_csc_edit` 支持调整场景总时长 `duration` 或焦点 `focusPoint`，焦点不会平移场景物体。缩短时长前请检查各元素的结束时间，工具不会自动重排轨道。

两种修改都需要新路径。先检查计划再用相同参数加 `confirm=true` 和 `expectedSha256=planSha256` 另存。可重新查询副本核对结果。场景渲染和游戏内效果需另行检查。

## 调整特效参数

调用 `ae_get_capabilities` 确认 `vfxPluginLoaded`。用 `ae_vfx_inspect` 读取 `vfx` 目录中的 XML。`section` 选 `emitters` 或 `effect_render_stacks`，`tier` 选 0、1、2。`ownTier` 表示字段实际来自哪一档，`inherited` 表示是否继承。`numericFields` 列出可改的数字属性。

`ae_vfx_edit` 接收源摘要、组件 `id`、`property` 名称、`field` 和新数值 `value`。默认只改选中档。`linked=true` 会同时修改旧值文本相同的档位。检查计划里按 0、1、2 排列的 `before` 和 `after` 后，传 `confirm=true` 和 `expectedSha256=planSha256` 另存新的 XML。这里只修改现有数值，未模拟粒子播放效果。

## 重定向动作与转换骑乘模式

先调用 `ae_get_capabilities` 检查 `retargetPluginLoaded` 和 `riderPluginLoaded`。工具调用 AE 对应内置插件。输入为已加载的 v7/v8 动作，源绑定骨架从当前生效的 `animations/skeletons/<骨架名>.anim` 获取。预检返回实际使用的骨架、文件和摘要。复核后带 `confirm=true` 及 `expectedSha256=planSha256` 再调用，只写入新 `.anim`。

- `ae_animation_retarget` 通过 `skeletonPackId` 和 `skeletonPath` 选目标骨架。先核对同名骨骼匹配和缺失清单，名称不同可传 `links=[{"target":"目标骨名","source":"原骨名"}]`。默认按骨长比例调整平移，`relativeScale=false` 可关闭。未匹配骨骼保留目标的局部绑定姿势。
- `ae_animation_rider` 使用骑手与坐骑配套动作、坐骑技术骨架和挂接骨名。`direction=attached` 转为挂接模式，`direction=synchronized` 转为同步模式。工具按归一化时间采样坐骑，不会自动修改动画槽位。输出仍需核对骑姿、挂接位置和脚部接触。

## 检查骨架和编辑蒙皮

用 `ae_skeleton_inspect` 读取绑定骨架的 `.anim`，可指定同包的 `inversePath` 核对 `.bone_inv_trans_mats`。`ae_skeleton_edit` 使用返回的源摘要、骨骼编号和局部平移量，在工程里创建新的骨架和同名逆矩阵。新路径的文件名决定新骨架名，不会联动修改已有模型或动画。先检查计划和两个目标路径，再带 `confirm=true` 及 `expectedSha256=planSha256` 确认。文件夹工程立即写入。若中断，用 `ae_project_verify` 检查 `receipt` 后重新预检，内容相同的输出会跳过。

在 Kitbash 中用 `ae_kitbash_skin` 查看可编辑网格的骨骼编号、影响顶点数和异常权重。再用 `ae_kitbash_geometry` 核对顶点。`ae_kitbash_set_weights` 将指定顶点全部改为同一组影响，例如两根骨骼的 `weights=[3,2]` 会转成 60% 和 40%。带上源摘要预检，确认计划后应用。可以撤销和重做，需另存模型才会写入工程。

## 查看与裁剪动画

先用 `ae_animation_sample` 读取指定包的 `.anim`。`frame` 从 0 开始，默认在整段动画内计数。指定 `part` 时从该段开头计数。返回全局帧、段内帧、各段长度和骨骼父子关系。平移为局部 XYZ，旋转为 XYZW 四元数。缺少的通道会省略，分页读取骨骼时使用 `nextOffset`。

用 `ae_animation_trim` 把第 10 到 14 帧另存为 5 帧动画时，传入 `firstFrame=10`、`lastFrame=14`、目标工程 `targetPackId` 和新的 `targetPath`。检查计划后带 `confirm=true` 和 `expectedSha256=planSha256` 重复请求。用新动画第 2 帧与原动画第 12 帧比对。需要查看姿势时，将新路径交给 `ae_vmd_preview`，指定同骨架的组合与机位。

## 编辑动画包副本

`ae_animpack_entries` 按名称筛选 `.animpack` 内部文件。保留返回的源摘要 `sourceSha256` 和条目原始索引 `index`。`ae_animpack_edit` 的 `extract` 把单个条目提取到新资产，`remove` 或 `replace` 生成新的动画包。替换还要传 `replacementPackId` 和同后缀的 `replacementPath`。先看预检结果，再带计划摘要确认。未改动的条目原样保留，不检查条目内部引用或游戏逻辑。

两种编辑都只创建新文件，文件夹工程立即落盘。不会改标签中未保存的内容或联动外部事件时间。普通 Pack 仍需单独保存。

## 批量复制和中断恢复

用 `ae_project_copy` 将已加载 Pack 中的文件复制到当前可编辑工程。例如将一个 WSModel 连同非游戏依赖按原路径复制到新包，首次传入以下参数。

```json
{
  "targetPackId": "目标包 ID",
  "files": [{"packId": "来源包 ID", "path": "models/coat.wsmodel"}],
  "includeDependencies": true
}
```

1. 先检查 `items` 和 `summary`。`same` 表示已有文件的内容相同，可以跳过。`conflict` 或 `excluded` 会阻止整批执行。`overrides` 提示其他已加载包中存在同一路径。自动展开依赖时保留包内路径，跳过游戏依赖，引用其他 Mod 需要明确开启 `includeExternal`。只复制指定文件时可为每项设置 `targetPath`，工具不自动改写引用。
2. 保留 `receipt` 和 `manifestSha256`。确认 `canApply=true` 后，用原参数加 `confirm=true` 和 `expectedSha256=预检返回的 planSha256` 执行。只有 `state="complete"` 表示整批核验完成。普通 Pack 仍需保存。文件夹工程逐个写入磁盘。
3. 如果中断或超时，先用 `ae_project_verify` 传入目标 `packId` 和原始 `receipt`。不要删除已写入的文件。用原复制参数加 `resumeSha256=原 manifestSha256` 重新预检。来源内容变化会被拒绝。若目标存在冲突，请先查明原因。用新计划摘要确认后只补缺失文件。
4. 打包并重新加载后，也可用新 `packId` 和同一份 `receipt` 核对文件。该核验只覆盖清单中的路径。详见[批量复制与核验](TECHNICAL.md#批量复制与核验)。

## 和 Blender 交换静态模型

使用二进制 glTF 2.0 文件 `.glb`。在 `ae_get_capabilities` 中检查 `gltfPluginLoaded` 和 `allowExchange`。导出和导入还需 `allowWrite`。可让同一智能体配合外部建模工具，也可以把文件交给其他支持 GLB 的客户端。插件不启动 Blender。

1. 从包中选一个 `.rigid_model_v2` 或 `.wsmodel`，给 `ae_gltf_export` 传 `packId`、`path` 和新文件名，例如 `model.glb`。若有未保存的 Kitbash 编辑，先另存模型，再指定新路径。检查 `plan.scene` 的三角面数以及 `triangleCountChanged`。核对后重复原参数，增加 `confirm=true` 和 `expectedSha256=预检返回的 planSha256`。
2. 在外部打开交换目录的 `model.glb`。编辑静态网格后导出为新的 `edited.glb`，使用内嵌缓冲区，关闭压缩和动画。不要引用其他文件或 URL。
3. 给 `ae_gltf_inspect` 传 `fileName="edited.glb"`。查看默认场景中的实例、面数、缺少法线或主 UV 的部件数。给 `ae_gltf_import` 传入该文件名、当前可编辑的 `targetPackId` 和新建的 `targetPath`，例如 `models/edited.rigid_model_v2`。核对导入计划，用此次预检摘要确认。最后打开新模型并检查四视角图。

**本节的两个基础工具只交换静态几何。** 带骨架及动作的交换请看[2.1.0 带蒙皮的 GLB 工具](MCP-2.1.md#模型骨架和交换)。 导出使用 LOD 0，带骨架的模型取绑定姿势。导入使用 AE 静态网格构建器，得到单级 RMV2。游戏材质绑定、贴图、权重和动画不会往返保留。导入后需另配材质和远景层级。详细限制见[静态 GLB 互通](TECHNICAL.md#静态-glb-互通)。

## 独立查看和转换贴图

无需打开编辑器标签。可先用 `ae_kitbash_material` 查贴图路径，再通过 `ae_resolve_asset` 取得提供该文件的 `packId`。

1. 给 `ae_texture_preview` 传入 `packId`、`path` 和可选的 `size`，获取最大一级贴图的 PNG 预览、源尺寸、格式、层级数和 SHA-256。`size` 限制预览长边，范围 32 至 768，默认 512，不放大小图。
2. `channel` 默认 `rgba`。想看透明区下的颜色可用 `rgb`。用 `red`、`green`、`blue` 或 `alpha` 查看单通道灰度图。
3. 给 `ae_texture_convert` 传入原 `packId` 和 `path`，再指定当前可编辑的 `targetPackId` 与全新的 `targetPath`。从 DDS 转 PNG 或从 PNG 转 DDS。先检查 `plan` 中的格式、尺寸、字节数和目标位置，再用原参数加 `confirm=true`、`expectedSha256=返回的 planSha256` 执行。文件夹工程立即落盘，普通 Pack 需另存。

**转换只输出最大一级。** PNG 输出为每通道 8 位，DDS 输出为未压缩的 BGRA8。游戏可能要求特定 BC 压缩、完整的多级贴图或法线通道处理。此版本适合检查和交换图像。详见[格式范围](TECHNICAL.md#贴图格式与转换)。

## 四视角预览和画面对比

`ae_kitbash_preview` 和 `ae_vmd_preview` 默认返回单图。要同时看四个方向，传 `multiView=true`。例如在 Kitbash 中指定 `size=768`、`yaw=0`、`pitch=0`、`lod=0`，返回一张 768 × 768 的 PNG。左上、右上、左下、右下分别为 0°、90°、180° 和 270°。每格的角度和坐标见 `views`。

1. 记下改动前的 `previewId`。在同一服务会话和 Kitbash 标签里编辑模型、试换 VMD 组合或切换 LOD。
2. 使用相同的 `size`、`yaw`、`pitch` 和 `multiView`，将上次的 `previewId` 传给 `compareTo`。省略 `center` 和 `distance` 即可沿用原机位。单图也可以比较。
3. 分别检查每格的 `difference.changedPixels` 和 `difference.bounds`，定位变化区域。`framing.outsideFrame` 大于零说明有顶点超出画面或深度范围。先调整机位再取基准。若模型包含被挡住的部件，单凭像素相同无法判断几何完全一致。

预览标识有效期最多 5 分钟，宿主总共只保留最近 6 次成功渲染的画面供比较。失效时重新取图。详见[预览参数与差异计算](TECHNICAL.md#多视角与像素对比)。

## 编辑顶点和三角面

1. 从 `ae_kitbash_scene` 选一个网格，用 `ae_kitbash_geometry` 查询。`element="faces"` 列出面编号及三个顶点编号。将顶点编号作为 `ids`，改用 `element="vertices"` 查看位置、UV、法线和骨骼权重。参考网格可查，编辑前先复制到目标 LOD。
2. 将查询返回的 `sourceSha256` 和同一组 `tabId`、`nodeId` 传给编辑工具。`ae_kitbash_edit_vertices` 可对 `vertexIds` 指定局部平移 `translation` 或主贴图坐标偏移 `uvOffset`。`ae_kitbash_edit_faces` 对 `faceIds` 执行复制 `copy`、拆分 `split` 或移除 `remove`。
3. 首次调用只预检。核对影响的面数、顶点示例或输出网格数。用相同参数再加 `confirm=true` 和 `expectedSha256=预检返回的 planSha256` 执行。每次执行后重新查询编号，拆分后先用返回的 `nodeIds` 定位两个新网格。
4. 本次改动仅影响选定网格。平移保留原法线和切线，移动共享顶点也会改变相邻面。请检查预览和其他 LOD。满意后再用 `ae_kitbash_save_model` 另存新文件。详见[几何编辑约定](TECHNICAL.md#几何编辑与历史)。

## 自动生成 LOD 和远景预览

LOD 0 是近景模型，后续层级用于更远的距离。只把头部复制到 LOD 0，远景可能缺少头部。建议先调整好新增部件的位置、大小和材质，再生成远景网格。

1. 调用 `ae_kitbash_generate_lods`，传入 `tabId` 和**新增部件在 LOD 0 的 `nodeIds`**。先看每级原有网格数和预计三角面数。默认保留旧网格，为新增部件生成各级副本，优先参照原模型的减面比例。
2. 核对后用相同参数加 `confirm=true` 执行。一次生成可以用返回的 `undoId` 整体撤销。若要替换整个模型的低精度层级，需显式传 `rebuild=true` 和全部 LOD 0 网格 ID。只有一级的模型也需传入全部 ID，默认扩展到四级。
3. 分别给 `ae_kitbash_preview` 传入 `lod=0`、`lod=1` 等，固定机位查看头饰、披风等细节。指定 `lod` 后只渲染该级可编辑模型，排除参考，不改变 AE 视口。轮廓变形时可撤销后用自定义 `ratios` 重新生成，例如 `[0.75, 0.5, 0.35]`。数值表示相对 LOD 0 的三角面保留比例。

## 跨 LOD 同步材质

1. 在当前 Kitbash 标签里，用 `ae_kitbash_material` 核对 LOD 0 网格的贴图。调用 `ae_kitbash_sync_material` 时传入 `tabId` 和 `sourceNodeId`，用 `slots: ["BaseColour"]` 只同步基础色。省略 `slots` 会同步全部已启用且非空的贴图槽。只同步参数时传空数组，并按需启用 `includeAlpha`、`includeEmissive`。
2. 检查 `items` 的层级、材质、匹配方式、原值和 `willChange`。自动匹配优先使用本次生成的网格对应关系，再按原材质路径匹配。遇到歧义时从 `ae_kitbash_scene` 取回远景网格 ID，用 `targetNodeIds` 明确指定。
3. 确认后重复调用，附加 `confirm=true` 和 `expectedSha256=上次返回的 planSha256`。改动可用一次 `ae_kitbash_undo` 撤销。`changeCount=0` 时不产生撤销记录。同步不写入 Pack。

## 只读试穿 VMD 组合

1. 用 `ae_vmd_composition` 传入 `packId` 和 `.variantmeshdefinition` 的 `path`。无需打开标签。`items` 列出每个槽位的候选编号、选中项和来源。`definition` 是槽位所在的变体文件，`reference` 是选中的模型或下一级变体，`geometry` 是实际使用的几何文件。文件可能来自不同 Pack。
2. 从 `ae_list_tabs` 选择一个已有 Kitbash 标签，给 `ae_vmd_preview` 传入 `tabId`、`packId` 和 `path`。它借用该标签的图形设备，渲染包中的组合。标签内的网格、未保存修改和相机保持原样。没有 Kitbash 标签时，可手动打开一个模型，或在有 UI 权限时用 `ae_open_asset` 打开。
3. 默认是骨架绑定姿势，有些附属模型会出现在脚边。需要查看实际动作姿势时，传入匹配骨架的 `animationPath` 和从 0 开始的 `frame`。例如天廷将军的待机动作可用 `animations/battle/humanoid01e/celestial_general/campaign/cam_hu1e_celestial_general_stand_idle_01.anim`。预览返回一张 PNG，`composition.pose.frameCount` 给出可选帧数。
4. 要换装，从目标行取 `slotKey` 和 `candidateNodeIds` 中的一个编号，给查询或预览传入 `choices`。同一份外部 VMD 在左右两侧各出现一次时，两行的 `slotKey` 不同，可只换右侧。如果先换了父级，先查询新分支，再把父级选择和子级选择一起传入。每次请求独立生效，省略选择即恢复默认。入口文件仍可使用 `sourceSha256` 和 `candidateNodeIds`。
5. 检查 `composition.rendered` 和 `composition.warnings`。没有对应骨骼的挂件会跳过并报告。对比外观时保持 `center`、`distance`、`yaw`、`pitch`、`size`、`lod` 和动作帧相同。

例如，右侧槽位返回的 `candidateNodeIds` 为 `[3, 4]`，要试第二个候选，可在参数中加入以下字段。将示例中的占位文字换成该行返回的完整 `slotKey`。文件内容或来源发生变化时，重新查询后再选。

```json
{
  "choices": [{"slotKey": "右侧槽位的完整标识", "candidateNodeId": 4}]
}
```

## 从预览追查缺失资源

组合查询的 `issueCount` 和预览的 `composition.issueCount` 会计入自动回退前失败的候选。即使最后能看到模型，仍可查看 `firstIssues` 中的前三条问题。

1. 用相同的 `packId`、`path` 和候选参数调用 `ae_vmd_issues`。如果指定候选导致预览失败，也可直接传入该选择。无需 Kitbash 标签。
2. 沿 `items[].trace` 逐级查看入口 VMD、外部 VMD、模型、材质及缺失文件。`selected=false` 表示问题出在未保留的分支或候选。`textureSlot` 可定位贴图用途。用 `nextOffset` 继续翻页。
3. 需要寻找同名文件时加 `findMatches=true`，从 `sameName.items` 查看已加载 Pack 中的路径和来源。每项最多显示五个有效路径。同名文件可能用途不同，工具不会自动替换。打包前仍用 `ae_check_model_dependencies` 检查所有候选。详见[组合规则](TECHNICAL.md#vmd-组合与预览)。

## 另存试穿组合

需要写入权限。`ae_vmd_save_composition` 直接读取包内变体，无需打开 Kitbash。每个非空槽位只保留当前选中的候选，包括默认选中和回退后选中的候选。空槽、隐藏槽、挂点、概率和保留分支的元数据会保留。只想改动个别节点并保留其他候选时，用下节的 `ae_vmd_edit`。

1. 先用 `ae_vmd_composition` 确认外观。将同一份 `packId`、`path`、`sourceSha256` 和选用的 `choices` 或 `candidateNodeIds` 传给 `ae_vmd_save_composition`。补充当前选中的可写 `targetPackId` 和未使用过的 `targetPath`。首次调用不传 `confirm`。
2. 检查 `files`、`fallbacks` 和 `dependencies`。如果目标为 `out/general.variantmeshdefinition`，入口写入该路径，嵌套引用依次另存到 `out/general_parts/part_001.variantmeshdefinition` 等文件。相同 VMD 被两处引用时会得到两份副本，左右两处的选择可不同。**模型、材质和贴图仍沿用原引用**。动作帧和机位只用于预览。
3. `canWrite=false` 时先修复依赖。`canWrite=true` 且 `dependencies.ready=false` 表示仍依赖其他 Mod，先确认这些依赖符合预期。核对完计划后，用原参数再传 `confirm=true` 和 `expectedSha256`，取值为上次返回的 `planSha256`。来源或计划发生变化时重新预检。
4. 用目标 Pack 和新入口路径调用 `ae_vmd_preview`，无需再传选择。文件夹工程会立即落盘，普通 Pack 需另行保存。打包前可把新入口传给 `ae_save_pack` 的 `modelPaths`，检查整个组合的依赖。多文件写入中途失败时请按预检清单检查已有文件，详见[另存规则](TECHNICAL.md#另存试穿组合)。

## 编辑 VMD 变体副本

1. 用 `ae_vmd_tree` 读取原版或 Mod 的 `.variantmeshdefinition`，按 `parentId` 找到槽位和候选的 `nodeId`。有后续页时用 `nextOffset` 继续。编号只适用于对应的 `sourceSha256`。
2. 用 `ae_vmd_edit` 传入来源 `packId`、`path`、`sourceSha256`，选中工程的 `targetPackId`、全新的 `targetPath` 和 `changes`。以下示例假设节点 3 对应要替换的身体候选，节点 8 是多余的独立头部槽位。实际调用时必须使用上一步查到的编号。

```json
[
  {"nodeId": 3, "action": "set", "model": "variantmeshes/my_mod/general.wsmodel"},
  {"nodeId": 8, "action": "remove"}
]
```

3. `remove` 会连同子节点和其中的元数据一起移除。先检查是否还有其他身体候选需要独立头部。核对预检中的 `changes` 和 `dependencies` 后，再加 `confirm=true` 和 `expectedSha256` 进行写入，哈希取预检的 `planSha256`。该工具仅新建副本，原文件保持不变。
4. 用 `ae_check_model_dependencies` 检查新 VMD，打包时把其包内路径放入 `modelPaths`。检查包括所有备选项和嵌套引用。新路径需由实际使用它的上层资产引用，插件不会自动更改游戏中的单位绑定。

## 另存模型和打包

1. 用 `ae_kitbash_save_model` 指定当前 `tabId`、选中的可编辑 `packId` 和新路径，例如 `variantmeshes/my_mod/general.wsmodel`。第一次不传 `confirm`，核对 `files`、`reusedMaterials`、`meshesPerLod` 和 `dependencies`。预检不会写文件。
2. 确认后用相同参数再调用一次，增加 `confirm=true` 和 `expectedSha256`，后者取上一步的 `planSha256`。文件夹工程立即写入，普通 Pack 先保存在内存中。已加载的同路径文件会阻止另存。模型发生变化时重新预检。
3. 用 `ae_check_model_dependencies` 检查已保存的模型，传入 `packId`、`path` 和 `issuesOnly=true`。`summary.ready=true` 表示检查到的引用均由本包或游戏提供。发现缺失文件、其他 Mod 依赖、路径覆盖或无效绑定时，先核对出处。[依赖检查范围](TECHNICAL.md#模型依赖检查)。
4. 另存保留源标签和撤销历史。`ae_save_pack` 默认拒绝在有未保存标签时执行。若只想将已写入工程的文件打成新包，传入 `packId`、全新的 `fileName`、`confirm=true` 和 `packFilesOnly=true`。此选项需要 UI 和写入权限。**需要在打包前拦截缺失依赖时，另传 `modelPaths`**，例如 `["variantmeshes/my_mod/general.wsmodel"]`。未传该参数时沿用原有保存行为。
5. 用 `ae_load_pack` 只读加载新包，再用 `ae_inspect_asset` 检查文件引用。验证模型时确认 `ae_resolve_asset` 指向新包，避免重名的工程文件干扰。用 `ae_open_asset` 在 Kitbash 打开副本，按相同机位预览。

**另存包含所有现有 LOD 和隐藏网格，排除参考组。** 生成 LOD 和同步材质需要分别调用。未改的外部材质通常沿用原路径，修改过的按 AE 模板新建。DDS 贴图和外部依赖不会自动复制到包中。撤销标签编辑不会删除已另存的文件。详见[保存范围](TECHNICAL.md#材质和模型文件)。

## 可直接交给智能体的任务

> 在测试工程里先预检一套场景副本。把指定 CSC 的焦点向上移动 1 个单位，把指定预制件里的对应引用指向新场景，再将指定 WEM 的前半段转为降低 3 dB 的 WAV。列出每项输入、目标、摘要、未验证引用和可能写盘的操作，先不要执行。

> 在当前工程里找出这段动画的骨架、片段长度和每段帧数。比较第 10 帧和第 14 帧的根骨位置。预检把第 10 至 14 帧另存到独立路径，保留原文件，等我确认后再写入。

> 比较烟雾特效在三档画质下的发射器参数。列出哪些属性继承自基础档。预检把第二档的风力影响系数调低 10%，只改这一档，给我看三档改动前后的数值。

> 查看当前 AssetEditor 的游戏、已加载的 Pack 和可用编辑器。搜索名称包含 celestial_general 的 wsmodel 文件，列出每个模型的几何文件与材质路径，再检查这些路径由哪一个 Pack 提供。保持只读。

> 在测试工程中，先确认选中的可编辑 Pack。将指定文件复制到新路径，替换唯一的一段文字，再回读核对修改。报告哪些内容已写入磁盘，等待我确认后再保存整个 Pack。

> 在当前 Kitbash 测试标签里，列出头部参考的网格并复制到可编辑 LOD 0。用同一机位分别预览复制前后和绕 Y 轴旋转 15 度后的模型。只显示可编辑模型，最后撤销旋转，保留复制出的部件，不保存文件。

> 读取当前选中网格的材质，列出贴图来源。把当前模型预检为 variantmeshes/my_mod/general.wsmodel，告诉我会写哪些文件、哪些材质继续引用原版、各级 LOD 分别有几个网格。等我确认后再另存。

> 把刚复制进 LOD 0 的头部补到其他层级，保留原有身体网格。逐级返回同机位预览和三角面数。预检另存时指出缺少的贴图和来自其他 Mod 的文件，暂不打包。

> 保持只读。找到天廷将军的 VMD，列出默认身体与头部候选及其来源。借用当前 Kitbash 标签，用原版待机动作第 0 帧，分别预览默认组合和第二套身体、第二个头部的组合。两张图使用相同机位，说明哪些部件没有显示。

> 检查这个 VMD 为什么显示成另一套外观。列出回退前失败的候选，从入口文件追查到每个缺失资源，并列出其他目录中同名文件的路径和来源 Pack。保持只读。

> 把刚才预览的第二套身体和头部组合预检为 variantmeshes/my_mod/outfit.variantmeshdefinition。列出将新建的变体文件、是否发生了候选回退、还依赖哪些其他 Mod。确认后再写入，写完用新入口按原机位和待机帧预览，暂不保存整个 Pack。

## 手动测试包

从 0.9.0 起，测试 ZIP 的根目录含 `plugin.json`、入口 DLL、`SETUP.txt` 和 `server` 子目录。手工解压时请使用单独的新文件夹，用启动器的 `-PluginFolder` 指向包含 `plugin.json` 的这一层。使用其他位置的匹配宿主时，可加 `-AssetEditorExe`。更新或卸载前先断开所有客户端并停止对应服务进程，在 AE 的插件管理页面操作并重启。卸载后移除客户端里的失效条目。

当前没有提供全编辑器菜单映射、任意脚本执行、删除资产、强制覆盖、通用三维编辑或游戏内验收。原始字节导入导出不做 glTF 或贴图格式转换。
