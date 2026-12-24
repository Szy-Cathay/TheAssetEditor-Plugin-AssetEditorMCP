# 更新记录 · Release notes

## AssetEditorMCP 2.4.0

**AssetEditor v0.81 (0.81.0) · Windows x64 · 124 MCP 工具**

从 2.0.1 升级后可使用 44 个新工具。本地 Git 功能使用可选的 Git Manager 0.3.5 和 Git for Windows。

- **工程和资源**　分页核查大型工程，打包后重开校验。扩展模型和骨架交换、动画编辑、资源报告及会话交换目录。
- **编辑器**　支持 SuperView 轨道编排、Kitbash 面与边选择、网格排序、着色器编辑、相机聚焦与重置、原生视口截图、场景节点和编辑器专属控件。
- **音频和插件**　检查和编辑支持的 Wwise 对象，查询插件目录，管理待安装和更新操作。
- **本地 Git**　用 `ae_git_action` 的 `actions` 查询 41 个动作。支持提交预审、分支与标签、储藏、版本恢复和冲突解决。对活动文件夹工程操作后，检查 `panelSynchronized`。需要单独授权，未新增远端管理功能。

**安装或更新**　保存工作并退出已连接的 MCP 客户端。在 AE 的 **文件 → 设置 → 插件 → 浏览** 中选择 AssetEditorMCP。若市场尚未刷新，下载 `asset-editor-mcp-2.4.0.zip`，直接选 **从文件安装**。重启 AE，重新连接客户端以刷新工具参数，再调用 `ae_status` 和 `ae_get_capabilities`。首次使用建议先只开读取权限。AE v0.80 用户可继续使用 [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1)。

## English

**AssetEditor v0.81 (0.81.0) · Windows x64 · 124 MCP tools**

This release adds 44 tools since 2.0.1. Inspect large projects in pages, verify rebuilt packs, arrange SuperView tracks, edit Kitbash selections and shaders, focus the viewport camera, capture previews, and work with scene nodes, animation frames and supported Wwise objects. New plugin tools cover the catalog and staged changes.

For local Git, install Git Manager 0.3.5 and Git for Windows. Use `ae_git_action` with `action="actions"` for 41 local operations including staging, commit review, branches, tags, stashes, recovery and conflict resolution. Active folder projects synchronize with the plugin panel. No new remote management features are included.

**Install or update** through **File → Settings → Plugins → Browse**. If the catalog has not refreshed yet, download `asset-editor-mcp-2.4.0.zip` and choose **Install from file**. Save your work and close connected MCP clients before updating. Restart AE, reconnect the client, and check `ae_status` and `ae_get_capabilities`. Start with read access only. Use [2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1) with AE v0.80.

[安装与权限](README.md) · [English setup](README.en.md) · [本地 Git](MCP-2.4.md) · [实测范围](MCP-2.4-validation.md)
