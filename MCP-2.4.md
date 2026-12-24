# AE MCP 2.4 · Git Manager 本地操作

适配 AE 0.81.0 和 Git Manager 0.3.5。沿用 `ae_git_status` 与 `ae_git_action` 两个工具，总数仍为 124。下列 41 个动作包括 13 个查询和 28 个需要确认的操作。2.2 和 2.3 文档记录的是旧版行为。从旧版本升级后请重新连接 MCP 客户端并刷新工具参数。参阅[本机验证报告](MCP-2.4-validation.md)。

## 选择工程

1. 通过 `ae_status`、`ae_get_capabilities`、`ae_list_plugins` 确认 PID、授权和 `git-manager` 的加载状态。`ae_git_status` 需要界面权限，`ae_git_action` 沿用界面、写入和交换目录权限。`ae_git_action(action="actions")` 可直接列出参数和动作。
2. 优先用 `ae_status.editablePackId` 作为 `packId`。只支持当前可编辑的文件夹工程。`ae_git_status(refresh=true)` 等待原生刷新，包含项目、分支、修订、可执行状态、范围、工作区与暂存数量、冲突数、草稿标记和提示。工程内外以 Git 仓库根目录为基准，`paths` 是相对仓库根的文件路径数组。嵌套工程的提交覆盖整个暂存区，应逐页检查 `outside`。
3. 也可用 `repository` 选择交换目录下一级的独立仓库。两个参数不能同时传。这个入口不切换活动工程，不能设置面板范围或草稿。目录需要已存在，初始化无需 AE 工程元数据。未加载匹配的 Git Manager 时，本地操作会返回错误。

## 查询

| `action` | 参数与结果 |
| --- | --- |
| `actions` | 列出后端、版本、动作和参数说明，无需指定仓库 |
| `status` | 当前 HEAD、分支、合并状态、工作区与暂存文件、仓库快照及索引摘要 |
| `author`、`review` | 当前作者及有效性，后者附草稿或指定的 `message`、全部暂存文件的分页结果 |
| `history`、`details` | 当前分支的分页历史，或按完整 `revision` 取提交说明和文件 |
| `branches`、`tags`、`stashes` | 本地分支、标签和储藏条目，返回原名和对象 ID |
| `compare` | 用 `name` 选本地分支或储藏，用 `revision` 选当前历史中的完整提交 ID，或用 `sourceTag` 选标签。返回版本间的文件差异，选择当前提交时返回可撤销的工作区变更 |
| `diff` | 用 `paths` 选文件，`area` 可为 `work`、`index`、`conflict`。传 `revision` 看单个提交的补丁。传 `area="compare"` 和比较目标看版本间的补丁。二进制和截断见返回标记 |
| `conflicts`、`conflict` | 冲突清单。单文件用 `paths` 选一个冲突文件，返回可编辑的 UTF-8 内容和换行格式 |

列表使用 `offset` 和 `limit`，每页 1 到 50 项，按 `nextOffset` 继续。`conflict` 的 `offset` 是 UTF-16 字符偏移。补丁受原生插件上限及 MCP 单次文本上限约束。`truncated=true` 时不要假设已读完整补丁。

## 需要确认的操作

第一遍只返回 `plan` 和 `planSha256`。检查目标、作用范围、文件、暂存区和备份标记。保持原参数，再加 `confirm=true` 和 `expectedSha256=<planSha256>`。上下文变化时重新审阅。写文件前先保存编辑器和工程。仓库及其 Git 配置、钩子和过滤器必须可信。

| `action` | 操作 |
| --- | --- |
| `init` | 在已保存且排除 `.git` 的 AE 工程按 Git 默认分支初始化。独立交换目录可指定 `name`，默认 `main` |
| `setScope`、`setMessage` | 用 `entire` 在工程范围与整个仓库间切换，用 `message` 写入面板提交草稿，空串清除。两项要求 `packId` |
| `stage`、`unstage` | 按 `paths` 暂存可见文件或取消暂存 |
| `stageVisible`、`unstageAll` | 暂存可见且允许操作的文件，或取消整个索引的暂存。批量操作不传路径 |
| `commit` | 提交全部已暂存内容。传 `message` 或使用面板草稿。使用草稿成功后原生面板清除草稿。另传不同说明时保留原草稿 |
| `branch`、`renameBranch`、`deleteBranch` | `name` 指定分支。创建可指定 `revision` 或 `sourceTag`。重命名另传 `newName`。只允许删除已合入的非当前分支 |
| `switch`、`merge` | 以 `name` 切换或合并本地分支。可快进时直接前进，分叉时原生流程可能停在待完成或冲突状态 |
| `tag`、`deleteTag` | 以 `name` 在 HEAD 创建轻量标签，或删除指定本地标签 |
| `stash`、`apply`、`pop`、`drop` | 储藏可传 `message` 和 `includeNew`。其他三项传清单中的准确 `name`，如 `stash@{0}`。应用和弹出可传 `restoreIndex`。有冲突时先检查储藏栈及冲突清单 |
| `restoreOne`、`restoreAll` | 用 `revision` 或 `sourceTag` 恢复旧版本到工作区。单文件需 `paths` 选一个文件，整版可能新增或删除文件 |
| `undoFile` | 用 `paths` 指定一个文件，从索引撤销未暂存的修改、删除或类型变化 |
| `ours`、`theirs`、`editConflict`、`resolved` | 以 `paths` 选一个冲突文件。依次为采用当前侧、采用传入侧、提交完整的 `resolution` 文本、将已手动解决的文件标为已解决 |
| `finish`、`abort` | 解决全部冲突后带 `message` 完成合并，或取消正在进行的合并。储藏冲突没有合并头时不适用 |

`authorName` 与 `authorEmail` 一起传，适用于预审、提交、储藏和合并。省略时读取面板会话作者或插件识别的 Git 配置。不会写入用户 Git 配置。`undoFile`、`ours`、`theirs`、`editConflict` 和 `abort` 由插件生成恢复目录，成功后返回 `backupPath`。`reloadProject=true` 提醒重新打开受影响的工程。

## 同步与边界

[适配层](Editors.AssetEditorMCP/GitManagerBridge.cs)使用 AE 已加载的服务实例。Git Manager 当前的领域类型为内部类型，MCP 按固定成员名调用。客户端无法指定反射目标、可执行文件或任意 Git 参数。版本变化后需要复核接口。未修改或捆绑 Git Manager 和 AE。

- [查询](Editors.AssetEditorMCP/NativeGitOperation.cs)和[写入](Editors.AssetEditorMCP/NativeGitWrites.cs)使用 `LocalGit`、`ProjectProbe` 和 `IGitProcess`。交换目录初始化、索引与祖先校验经插件的进程服务执行。活动工程写入通过 `GitPanelModel.Perform` 管理忙碌状态并等待刷新。编辑面板草稿和范围直接调用原生属性。
- `applied=true` 表示操作执行完毕。合并后检查 `state.mergeHead`、`state.unmerged`、`state.conflicts`。活动工程另看 `panelSynchronized`。为 `false` 或客户端断线时，先刷新 `ae_git_status` 并查询仓库，避免重复执行。独立交换目录没有对应面板。
- 已有 `fetch`、`pull`、`push` 保持原有独立入口和授权边界，不属于以上本地动作。未增加远端管理、Git 安装、打开网页或桌面输入功能。
