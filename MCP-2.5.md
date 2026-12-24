# AssetEditorMCP 2.5.0 工程与原生命令

适用 AE 0.81.0 和 AssetEditorMCP 2.5.0。从 2.4.0 升级后，重启 AE 并重连客户端，检查工具清单中是否出现本页的四个新工具。在同一台电脑上开启多个 AE 时，先用服务器环境变量 ASSETEDITOR_MCP_PID 指定进程。连接后核对 ae_status 的 processId、pluginVersion 和 ae_get_capabilities 的工具名及权限。

## 从磁盘打开已有的文件夹工程

只需要工程目录的绝对路径。选含 aeproject.json 的那个文件夹，不用先在 AE 点开，也不用把整个项目搬到交换目录。以下路径为示例。

第一步调用 ae_open_project 预览。

~~~json
{"path":"D:\\Mods\\我的工程"}
~~~

核对 plan.path、plan.activate、当前可编辑包、游戏目录、是否要写回工程设置。第二步仍调用 ae_open_project，原样带回上一步的 planSha256。

~~~json
{"path":"D:\\Mods\\我的工程","confirm":true,"expectedSha256":"替换成刚收到的 planSha256"}
~~~

成功时读顶层 packId。用 ae_status 检查 editablePackId，用 ae_list_packs 确认 systemFilePath 和 writesImmediately。后续 ae_read_text、ae_write_text、ae_git_action 使用这个会话内返回的 packId。工程写入会直接落盘。重复打开同一路径会复用已加载对象。只挂载、不切换编辑目标可在两次请求中都传 activate=false。这个参数不会把工程变成只读。

需要 UI、写入和文件交换三项授权。这些权限组合允许访问交换目录之外的本机工程和 Pack，仅授予可信客户端。缺少工程设置、游戏目录不可用、切换目标会影响未保存编辑、目录包含链接或确认摘要过期时，读取错误并重新预览。打开已有工程不会自动新建工程。AE 原生加载器有可能规范化工程设置。首次构建游戏缓存、异常 Pack 的格式警告和重复文件选择仍可能出现原生对话框。

## 工程管理

ae_project_action 的 action 参数可选下列操作。recent 和 settings 为查询，其他操作沿用预览和确认流程。

| action | 参数及作用 |
| --- | --- |
| openGame | 加载已配置的游戏包。可传 game，不传使用当前游戏。打开工程时会按需加载当前游戏。 |
| recent / reopen / clearRecent | 查看最近打开记录、用 path 重开、清空记录。清空不会删除文件。 |
| create | path 为要初始化的工程目录。会创建设置并扫描已有文件。请核对目录，尤其是非空目录。 |
| importPack | sourcePackPath 为源 Pack，path 为新的或空的目标文件夹。拒绝目录穿越、隐藏元数据和文件目录重名。 |
| openPack / reference | path 为 .pack 的绝对路径。前者要求 AE 直接编辑开关打开，后者以只读方式加载。 |
| settings / configure | packId 指向已加载工程。configure 可指定 outputPath 和 corruptionDetection。 |
| build | packId 指向当前文件夹工程。使用工程设置的输出位置，也可传 outputPath。覆盖时提供交换目录内未占用的 .bak 文件名 backupFileName。 |

ae_pack_action 的 reload 也支持文件夹工程。重新挂载会返回新的 packId。renameFolder 的 targetPath 为同级目录的新相对路径。removeFolder 要求在工程外的交换目录创建全新 ZIP 并完整回读校验，单文件 remove 用 .bak。先检查 plan.sample、范围、数量和备份位置。导入或生成多文件时若发生 I/O 错误，复查已写入的条目后再继续。

## 查找原生命令

1. 调用 ae_native_commands。省略 tabId 查宿主和菜单，传 tabId 查当前编辑器，传 path 可查 ae_editor_controls 给出的子面板。query 过滤命令名，按 nextOffset 翻页。菜单、树节点、已挂载视图及弹窗的可用项可能随上下文变化。
2. 选中本连接打开的标签，使用同一 tabId、path 和刚查到的 id 调用 ae_native_call。arguments 是按 parameters 命名的对象。树命令传 packId 和可选的相对 path。文件参数用 {"packId":"…","path":"…"}，场景节点用 {"nodeId":"…"}，标签用 {"tabId":"…"}，已绑定动作或骨架用 {"slot":0}，关键帧可加 frame，音频表格参数用 {"audioRow":"editor"} 或所选行序号 {"audioRow":0}。
3. 核对预览，确认时加 confirm=true 和 expectedSha256。requiresInteractive 为真时还要单独传 interactive=true。这类命令可能打开窗口、读写剪贴板、启动外部程序、清理数据或更改全局设置。无人值守时优先使用专用接口。不要自动批准整个列表。
4. dispatched 只表示已将调用交给原生命令。检查 AE 状态、文件内容或输出摘要，尤其是异步命令和可取消对话框。工具不会模拟键鼠。不要保存带会话 ID 的命令用于下一次连接。

例如，先用 ae_native_commands 搜索 ExpandNodeCommand，在返回的 MainApplication 项中选择当前 id。将 id 和 arguments 交给 ae_native_call。

~~~json
{"id":"替换成返回的 id","arguments":{"packId":"替换成当前工程 ID","path":"variantmeshes"}}
~~~

### 查询弹窗和关闭本次打开的窗口

对新建工程、设置、关于、音频工具、Kitbash 工具、骨骼映射等窗口，优先选择带有 opensDialog 的入口。部分窗口需要已加载的模型、骨架或特定选区。只有明确允许显示窗口时才确认。queued=true 和 dialogId 表示已排队。在同一连接里不带 tabId 查询 ae_native_commands，检查 dialog.id、state 和 error。等到 open 后，按 view/ 前缀查当前窗口的命令。主程序忙于加载数据时查询可能需要等待。

关闭时查询 CloseOwnedDialog，对返回的 id 执行预览、明确交互授权和确认。核对 closed 状态。只能关闭本连接通过上述入口创建并识别到的那一个窗口。不能借此关闭用户之前打开的窗口。断线前先关闭自己的窗口。其他原生命令如果调起系统文件选择器、询问框或外部程序，仍可能需要人工响应。

### 编辑器的子面板

ae_native_commands 接受 tabId 和 path。以下路径在对应编辑器的测试样本中检查。列表索引会随选择和数据改变，先用 ae_editor_controls 逐级查询。获取 id 后，使用同一组 tabId 和 path 预览。

| 编辑器 | path | 操作 |
| --- | --- | --- |
| MountTool_Editor | /AttachPoint | 选择挂点骨架 |
| MountTool_Editor | /AttachedRiders | 单条或整套骑手动作在挂接和同步模式间转换，保存转换结果 |
| MountTool_Editor | /AttachedMountChange | 适配动作集、保存槽位 |
| AnimationRetarget_Editor | /BoneManager 或 /SaveManager | 骨骼管理和保存设置 |
| Kitbash_Editor | /SceneNodeEditor/CurrentEditor/Material | 先选中带权重的网格，再查看材质支持的操作 |
| Vfx_Editor | /Rows/行号/Curve | 选中包含曲线的节点后添加或删除通道及关键点 |

### 可直接指定参数的编辑器操作

| id | 用途 |
| --- | --- |
| editor/reorder | 当前标签为源，target 为目标标签引用，after 为相对顺序。相邻标签按 AE 规则互换。 |
| editor/reload | file 必须是标签已打开的文件。多文件编辑器使用 ReloadFile，单文件编辑器使用 LoadFile。 |
| editor/canImport | 用 file 询问原生编辑器是否支持导入。 |
| editor/window | 以独立窗口打开 file，可给 editorId。必须允许交互。通过本连接的 dialogId 查询并关闭独立窗口。 |
| campaign/fragments | source 指向 .animpack，可按 query 和 offset 查可转换的战斗动作集。 |
| campaign/generate | 指定 source、sourceSha256、fragment、targetPackId 和新的 .bin targetPath，可传 freezeRider、forceGround。写入被引用的派生动作和战役动作集。 |
| campaign/freeze | source 指向 .anim，传 sourceSha256、targetPackId 和新的 .anim targetPath。使用 AE 原生 animroot 冻结规则。 |

### 获取可用对象

在已打开的编辑器中执行以下查询。将 tabId 换成本次连接打开的活动标签。只查宿主窗口时省略 tabId。对象 ID 仅在对应实例仍存在时可用，切换场景或重开窗口后要重新查询。

~~~json
{"query":"@context","tabId":"当前标签 ID","limit":100}
~~~

- 场景返回 items、nodeId、parentId、类型和网格信息。用 nextOffset 继续查询。Kitbash 可执行 `scene/inspect`，传 `{"nodeId":"节点 ID"}`，然后重新枚举命令。选中网格后可查 `mesh/CopyPivotToAllMeshesCommand`，主节点下有 `mainNode/ResetAttachmentPointListCommand` 和 `mainNode/@CopyTexturesToOutputPack`。
- 时间轴返回 timelines。对 `timeline/{timelineId}/click` 传 `{"item":"返回的项目 ID"}`。项目必须来自同一条时间轴。
- 窗口返回 dialog、panels、tags 和可用的导入状态。设置窗口的插件、市场和待变更列表位于 panels。传参时，`child/installed/RemoveSelectedCommand` 用 `{"plugin":"插件条目 ID"}`，`child/changes/CancelCommand` 和 `child/browser/OpenRepoCommand` 用 `{"parameter":{"itemId":"条目 ID"}}`。清理、移除和外链会产生实际副作用。清理只能选择 AE 列出的目录。对已经打开的用户窗口不会授予会话所有权。
- 先加载网格再打开 PinTool。对象模式下通过 `child/wrap/AddFromSelectionCommand` 和 `child/wrap/ClearSourceMeshesCommand` 操作源网格。顶点模式下可用 `child/pin/SetSelectionCommand`。通过 sourceMeshes、pinnedVertices 回读。MeshFitter 用 `meshFitter/selectBone`，index 从 0 起，范围见 meshBoneCount。再查询 CopyScaleToChildren 和 ResetOffsetTransforms。
- `selection/open` 接收 items 字符串数组。`selection/SelectAll` 和 `selection/DeselectAll` 返回 selected。片段命名、重命名和新建元数据窗口用 `dialog/submit` 提交 name，元数据必须使用 tags 列出的名称。更新窗口的 newerReleases 使用 `[{"releaseVersion":"0.82.0"}]` 这样的版本参数，只提供版本选择和跳过，不能指定下载地址。
- `DisplayImportFileToolCommand` 可传 packFileContainer、packPath 和交换目录的 exchangeFile，直接进入 AE 导入窗口。`import/start` 启动异步导入。需要取消时在操作仍运行且导入器支持取消的条件下执行 CancelImportCommand。回查 importActive、importTask、importError 和目标包文件。任务结束可能表示用户已取消，仍要核对结果。

### 专门参数

| 参数 | 约束 |
| --- | --- |
| `{"tabId":"动画包标签 ID"}` | 动画包编辑器命令使用本身。批量导出器中的同一组命令要引用本连接打开的动画包编辑器。 |
| `{"slot":0,"startFrame":12,"endFrame":15}` | 从已绑定动作构造原生骨骼剪贴板数据，不访问系统剪贴板。 |
| `{"motion":{"packId":"包 ID","path":"动作路径"},"frame":0}` | 需要活动的骨骼选区和有效帧。 |
| `{"original":0,"replacement":1}` | 骨骼索引映射项，两端均为 0 至 255。 |
| `{"nodeId":"网格 ID"}` | 按声明类型解析网格、几何、材质等。读取动画帧需先加载对应动作。 |
| `{"audioFile":"sample.wav"}` | 音频编辑器所需的交换目录 WAV。 |
| `{"columns":{"State":"sample"}}` | 构造原生表格行。列名和项目树选区必须匹配，台词事件按对应状态组命名，带下划线的列名遵循 AE 表格规则。 |

[21 项控件](MCP-2.5-controls.csv) · [带参命令结果](MCP-2.5-parameters.csv) · [实测报告](MCP-2.5-validation.md) · [工具调用次数](MCP-2.5-tools.csv) · [原生入口](MCP-2.5-native.csv) · [确认调用记录](MCP-2.5-dispatch.csv) · [源码对照](MCP-2.5-commands.csv) · [接口声明](MCP-2.5-interfaces.csv)
