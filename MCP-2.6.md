# 多个 AI 会话一起使用 AssetEditor

适用于 AssetEditor 0.81.0 和 AssetEditorMCP 2.6.0。保留原有 128 个工具，新增 `ae_session`。[实测记录](MCP-2.6-validation.md) · [逐项结果](MCP-2.6-test.3-tools.csv)。

## 一个会话工作，另一个会话测试

1. 先保存工作。首次从 2.5.0 升级时，完整退出并重新打开 AE，再让每个 AI 客户端重新启动它的 MCP 服务。
2. 工作会话用标准安装目录里的服务。通常不用填写进程编号。
3. 启动测试 AE 时，只给该测试进程设置 `ASSETEDITOR_MCP_ROLE=test`。测试应使用独立的 AE 配置、插件目录和工程副本。
4. 测试客户端先调用 `ae_session`，传入 `{"action":"list"}`。在 `instances` 找到目标进程，核对 `role` 和 `processId`。
5. 把目标的 `instanceId` 原样填入下方示例。第一次预览，核对进程和角色。第二次才切换。

```json
{"action":"select","instanceId":"替换成清单里的完整编号"}
```

```json
{"action":"select","instanceId":"替换成清单里的完整编号","confirm":true}
```

6. 调用 `ae_status` 核对进程、版本和权限。重新调用 `ae_get_capabilities`、`ae_list_packs`、`ae_list_tabs`。丢弃上一实例的临时 ID、旧预览和确认摘要。

一个 stdio 服务进程对应一个会话。请给工作和测试分别启动服务。如果客户端让几个聊天共用同一个服务进程，它们也会共用实例选择和标签归属。独立服务可以连同一 AE。每个 AE 有 4 个连接位置，编辑器调用依次执行。长操作可能让同一 AE 的其他请求等待。

## 连接选择规则

| 设置位置 | 变量 | 行为 |
|---|---|---|
| MCP 服务 | `ASSETEDITOR_MCP_PID` | 优先级最高。固定指定 PID，不能通过工具切换。重启 AE 后先核对进程编号，再重连。 |
| MCP 服务 | `ASSETEDITOR_MCP_TARGET` | 可选 `work` 或 `test`。只从该角色中选择。多个候选时需明确选择。 |
| AE 进程 | `ASSETEDITOR_MCP_ROLE` | 显式标记 `work` 或 `test`。不要把临时测试设置写成全局变量。 |

未显式设置时，标准用户插件目录启动的服务只自动选择唯一的工作 AE。其他目录启动的服务只自动选择从同一目录加载插件的唯一测试 AE。新版 AE 插件从标准目录加载，且没有指定额外插件路径时默认标为工作实例。外部插件目录、指定了 `ASSETEDITOR_PLUGIN_PATHS` 的宿主默认标为测试。老插件根据进程中实际加载的 DLL 目录识别，无法确认的实例需手动选择。

`list` 不会打开工程。服务首次路由请求时绑定进程和启动时间。启动其他 AE 不改变绑定。绑定的进程退出后，原连接拒绝自动转到其他实例。用 `list` 重新发现并明确选择。切换失败会保留原绑定。超时后先回读状态，已发送的写入有可能完成。

## 两个会话需要改同一工程时

写入前用 `ae_session` 的 `reserve`。只传 `packId` 可保留当前可编辑工程，只传 `tabId` 可保留一个标签。省略两项会保留当前 AE 的整个编辑器。先省略 `confirm` 查看目标，再加 `confirm=true` 生效。需要写权限，保留标签还需 UI 权限。

```json
{"action":"reserve","packId":"替换为当前工程编号","seconds":120,"confirm":true}
```

另一个会话可用 `{"action":"locks"}` 查询范围、剩余时间和是否属于自己。完成编辑后或切换实例前释放。

```json
{"action":"release","packId":"替换为当前工程编号","confirm":true}
```

- 默认 120 秒，可指定 15 至 600 秒。原会话重复保留可续期。到期或服务进程退出后自动释放。另一会话不能代为释放。
- 仍可查询状态、读取文本。涉及多个标签或工程的原生命令和工程切换会保守地拒绝执行。活跃会话创建的标签还有归属检查。写入冲突后应重新读取资源并生成新的操作预览。
- 在同一个 Windows 用户会话内，新版插件按本地工程目录或 Pack 的规范化绝对路径协调直接写入。不同路径别名、其他程序、手动编辑、旧版插件、同一工程内的任意外部输出路径不在统一保护范围内。保留整个编辑器只作用于那个 AE。测试仍应使用工程副本。

## 更新工具清单

从 2.6.0 起，服务会检测安装目录中的兼容服务程序集更新，完整加载新工具后切换清单，并发送 `notifications/tools/list_changed`。客户端应再次调用 `tools/list`。也可调用 `ae_session` 并传入 `{"action":"refresh"}`。查询 `list` 返回的 `catalog` 可以核对服务清单版本、工具数和上次加载错误。刷新保留连接目标，不会替换已运行 AE 中的插件 DLL。

2.5.0 旧服务没有这套逻辑。客户端忽略通知、服务依赖改变或更新不兼容时，需要重连。AE 本身的插件更新需要完整重启。遇到清单和 `ae_get_capabilities` 数量不同，先对照 `ae_status.pluginVersion` 和 `catalog.version`。

## Git Manager

从 2.6.0 起，Git Manager 更新后，只要原有接口兼容，就可以继续使用原来的操作。版本号只用于显示。新功能需要另行接入。如果 Git Manager 移除或改变了某个接口，依赖它的操作可能需要适配。

用 `ae_git_action` 传入 `{"action":"actions"}` 查看当前已接入的本地操作。`supportsPackExclusions` 表示是否检测到打包排除接口。`ae_git_status` 返回的 `gitManagerVersion` 是当前实际加载的版本。参见[三个版本的 41 个本地动作](MCP-2.6-test.3-git.csv)。本次未调整远端管理。

面板提供对应字段时，`ae_git_status` 还会返回 `pendingLfs` 和 `hasPackMetadata`。当文件夹工程中仍有未排除的 Git 元数据时，构建会被拦截。当 `supportsPackExclusions` 为 `true` 时，先保存工程，用 `ae_pack_action` 预览排除单个文件。

```json
{"action":"exclude","packId":"替换为当前工程编号","path":".gitattributes"}
```

核对预览，将返回的 `planSha256` 作为 `expectedSha256`，在原参数上加 `confirm=true` 再调用。工程配置发生变化后要重新预览。操作通过 Git Manager 更新打包排除设置并刷新面板，保留磁盘文件及 Git 跟踪状态。

## English

Version 2.6.0 checks interfaces at runtime. Compatible Git Manager updates keep working. New features and breaking changes can require an MCP update. Check `supportsPackExclusions` with `ae_git_action` and `action=actions`. If available, `ae_git_status` shows `pendingLfs` and `hasPackMetadata`. Preview `ae_pack_action` with `action=exclude`, the project pack ID and the metadata path. Confirm with the returned plan hash as `expectedSha256`. This changes Pack inclusion while preserving the local file and its Git tracking state.

Run one stdio server per independent client. The installed server binds to the unique work process. Start a test AE with `ASSETEDITOR_MCP_ROLE=test` and a separate profile and project. Set `ASSETEDITOR_MCP_PID` on a dedicated server to pin it, or use `ae_session` with `{"action":"list"}`. Preview `select` with the returned `instanceId`, then repeat with `confirm=true`. A pinned server cannot switch. A failed switch preserves its previous binding. If AE exits, rediscover it explicitly. Refresh pack and tab IDs after switching.

Use `reserve` and `release` with `confirm=true` and either `packId` or `tabId`. Omitting both reserves the editor. Use `locks` to inspect leases. Reservations last 15–600 seconds, default 120. Use separate projects for tests. Reservations coordinate MCP clients only and do not prevent outside edits.

On first upgrade, restart AE and reconnect each client. Compatible server updates trigger `notifications/tools/list_changed`. Use `refresh` to request another notification. Reconnect clients that keep a stale tool list. AE must restart to load new plug-in code.
