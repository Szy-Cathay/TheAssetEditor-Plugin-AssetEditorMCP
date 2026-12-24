# 更新记录 · Release notes

## AssetEditorMCP 2.6.0

- 新增 [`ae_session`](MCP-2.6.md)，共 129 个工具。工作和测试会话可以分别绑定到不同的 AE。目标退出后停止发送操作，用户可明确切换到另一个实例。
- 支持查询和刷新工具清单。编辑器、工程和标签可以限时占用，避免多个会话同时写入同一资源。
- Git Manager 按接口判断兼容性，保留 41 个本地操作。已验证 0.3.5、0.6.0 和 0.6.1。配合 0.6.1 可查看待处理的 LFS 数量，并将 Git 元数据排除在 Pack 外。见[验证记录](MCP-2.6-validation.md)。

### English · 2.6.0

- Use [`ae_session`](MCP-2.6.md#english) to bind separate work and test clients, switch instances explicitly, refresh the tool list and reserve resources for edits. The server stops routing operations when its target exits. The catalog now contains 129 tools.
- Local Git operations use the available Git Manager interfaces. Tested with 0.3.5, 0.6.0 and 0.6.1. With 0.6.1, check pending LFS items and exclude Git metadata from Pack builds.

## AssetEditorMCP 2.5.0

**AssetEditor v0.81 (0.81.0) · Windows x64 · 128 个 MCP 工具**

- **直接打开文件夹工程**　把含有 `aeproject.json` 的文件夹绝对路径传给 `ae_open_project`。无需提前挂载或复制到交换目录。再次打开同一工程会复用已有工程。
- **管理工程**　用 `ae_project_action` 新建工程、导入 Pack、读取最近列表、重新打开、配置输出或构建。文件夹内的写入立即生效。
- **查找和执行原生命令**　用 `ae_native_commands` 获取当前菜单、文件树、编辑器和窗口的可用命令。用 `@context` 查询场景节点、时间轴项目和窗口条目。用 `ae_native_call` 预览并确认调用。
- **验证范围**　验收版在隔离 AE 中回归了 128 个工具，执行了 237 条带参入口。另有 21 项控件接入，其中 17 项执行，4 项外部程序入口未启动。文件树菜单另执行 24/30 项。Git Manager 仍仅接入本地操作。

**更新**　保存工作，退出已连接的 MCP 客户端。在 AE **文件 → 设置 → 插件 → 浏览** 中更新。若市场仍显示旧版，下载 `asset-editor-mcp-2.5.0.zip`，选择 **从文件安装**。完全重启 AE，再重连客户端，检查 `ae_status` 和 `ae_get_capabilities`。首次使用建议只开读取权限。工程和原生执行工具可能修改交换目录以外的文件、打开窗口或启动外部程序，仅向可信客户端授予所需权限。

## English

**AssetEditorMCP 2.5.0 · AssetEditor v0.81 (0.81.0) · Windows x64 · 128 tools**

Open an existing folder project by passing the absolute directory containing `aeproject.json` to `ae_open_project`. Use `ae_project_action` to create, import, reopen, configure or build a project. Folder writes take effect immediately.

Discover commands with `ae_native_commands`. Query `@context` for live objects, then preview and confirm a specific command with `ae_native_call`. The acceptance run exercised all 128 tools and 237 parameterized entries. It also exercised 17 of 21 additional controls and 24 of 30 file tree entries. The report lists external programs and other effects left untested. Git Manager integration remains local.

**Update**　Save your work and close connected MCP clients. Update in **File → Settings → Plugins → Browse** or install `asset-editor-mcp-2.5.0.zip` using **Install from file**. Restart AE and reconnect the client to refresh the tool list. Start with read access. Project and native operations can write outside the exchange folder, open windows or launch external applications.

[安装说明](README.md) · [English setup](README.en.md) · [调用指南](MCP-2.5.md) · [实测与限制](MCP-2.5-validation.md) · [逐项执行记录](MCP-2.5-parameters.csv)

## AssetEditorMCP 2.4.0

**AssetEditor v0.81 (0.81.0) · Windows x64 · 124 MCP 工具**

从 2.0.1 升级后可使用 44 个新工具。本地 Git 功能使用可选的 Git Manager 0.3.5 和 Git for Windows。

- **工程和资源**　分页核查大型工程，打包后重开校验。扩展模型和骨架交换、动画编辑、资源报告及会话交换目录。
- **编辑器**　支持 SuperView 轨道编排、Kitbash 面与边选择、网格排序、着色器编辑、相机聚焦与重置、原生视口截图、场景节点和编辑器专属控件。
- **音频和插件**　检查和编辑支持的 Wwise 对象，查询插件目录，管理待安装和更新操作。
- **本地 Git**　用 `ae_git_action` 的 `actions` 查询 41 个动作。支持提交预审、分支与标签、储藏、版本恢复和冲突解决。对活动文件夹工程操作后，检查 `panelSynchronized`。需要单独授权，未新增远端管理功能。

**安装或更新**　保存工作并退出已连接的 MCP 客户端。在 AE 的 **文件 → 设置 → 插件 → 浏览** 中选择 AssetEditorMCP。若市场尚未刷新，下载 `asset-editor-mcp-2.4.0.zip`，直接选 **从文件安装**。重启 AE，重新连接客户端以刷新工具参数，再调用 `ae_status` 和 `ae_get_capabilities`。首次使用建议先只开读取权限。AE v0.80 用户可继续使用 [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1)。

### English · 2.4.0

**AssetEditor v0.81 (0.81.0) · Windows x64 · 124 MCP tools**

This release adds 44 tools since 2.0.1. Inspect large projects in pages, verify rebuilt packs, arrange SuperView tracks, edit Kitbash selections and shaders, focus the viewport camera, capture previews, and work with scene nodes, animation frames and supported Wwise objects. New plugin tools cover the catalog and staged changes.

For local Git, install Git Manager 0.3.5 and Git for Windows. Use `ae_git_action` with `action="actions"` for 41 local operations including staging, commit review, branches, tags, stashes, recovery and conflict resolution. Active folder projects synchronize with the plugin panel. No new remote management features are included.

**Install or update** through **File → Settings → Plugins → Browse**. If the catalog has not refreshed yet, download `asset-editor-mcp-2.4.0.zip` and choose **Install from file**. Save your work and close connected MCP clients before updating. Restart AE, reconnect the client, and check `ae_status` and `ae_get_capabilities`. Start with read access only. Use [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1) with AE v0.80.

[安装与权限](README.md) · [English setup](README.en.md) · [本地 Git](MCP-2.4.md) · [实测范围](MCP-2.4-validation.md)
