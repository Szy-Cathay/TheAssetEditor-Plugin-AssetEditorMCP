# AssetEditorMCP 2.3.0 使用指南

适配 AssetEditor 0.81.0。本次在 [2.2 的 113 个工具](MCP-2.2.md)上增加 11 个，合计 124 个。查看[逐工具实测](MCP-2.3-validation.md)和[源码命令对照表](MCP-2.3-commands.csv)。本页保留 2.3 开发阶段的编辑器功能说明。最新本地 Git 行为见 [2.4 指南](MCP-2.4.md)。

## 调用顺序

先看 `ae_status` 和 `ae_get_capabilities`，确认目标进程、设置和授权。打开文件前查 `ae_list_packs`、`ae_list_editors` 和 `ae_editor_capabilities`。打开后使用返回的 `tabId`。多实例环境用服务环境变量 `ASSETEDITOR_MCP_PID` 指定进程。更新后重新启动 stdio 服务获取新工具清单。已运行的宿主不会自动换入新 DLL。

面板编辑、模型槽位和场景新增需要本会话打开并选中的标签。需要确认的工具先省略 `confirm` 检查方案，再用原参数加 `confirm=true` 和 `expectedSha256=返回的 planSha256`。文件的 `sourceSha256` 单独从查询结果获取。修改后回读，状态变化时重新预检。数组下标从零开始。不同进程、会话或标签切换后请重新获取相关 ID。

## 新入口

| 工具 | 操作 |
| --- | --- |
| `ae_kitbash_selection` | `faces`、`vertices`、`edges` 按三角面、顶点、边的端点对选择。支持 `replace/add/remove/toggle`，另有 `status/clear/grow/toVertices/toFaces/all/invert`。`weld` 控制是否跨同位置顶点扩展，`falloff` 调整顶点衰减。 |
| `ae_kitbash_arrange` | `sort` 在 LOD 内按名称排序，`order` 指定全部直接同级网格的顺序。支持改名、显示、隐藏、独显、全部显示、复制枢轴、简化、按连通部分拆分、删除低层 LOD 和从暂停动画创建静态副本。用返回的 `undoId` 撤销。 |
| `ae_viewport_camera` | `status/focus/scene/reset/set`。`lookAt` 是三维目标，`yaw/pitch` 用度数。支持透视和正交，先选择对应标签，聚焦前先选几何。 |
| `ae_viewport_render` | 不传 `settings` 读取渲染状态。可修改网格、剔除、灯光强度、角度、RGB 和三组阵营色。RGB 各通道为 0 到 1。保存 `before` 并传回 `settings` 可还原。 |
| `ae_editor_controls` | 空路径检查根对象，按 `items[].path` 逐层查看面板、命令、数组和选项。`offset/limit` 分页。`snapshot` 指明可另存格式。 |
| `ae_editor_control` | `set` 传类型匹配的 `value`，`select` 传枚举得到的 `itemPath`，`invoke` 调用已适配的命令。以实际返回的 `action` 和当前选择为准。 |
| `ae_editor_bind` | `list` 查看槽位，`load` 配合 `slot/packId/meshPath/animationPath` 载入空槽位。关键帧可先设置 `/WithMount`，重定向只写入源和目标。骨架仅接受参照网格。VFX 使用 `.rigid_model_v2`，可用 `/ClearModelCommand` 清除。 |
| `ae_editor_snapshot` | 指定 `targetPackId/targetPath`，用原生序列化器另存新副本。支持 BMD、CSC、VFX、META、战役 BIN、动画包、音乐与音频工程、关键帧动作、骨架及文本转换器。骨架副本按目标文件名重命名，并写入匹配的逆矩阵。`XML_Anim_Editor` 和 `XML_InvBoneEditor` 仅提供只读诊断文本，目标使用 `.txt`。要生成二进制，请用 `ae_animation_frames`、`ae_animation_keyframes` 或 `ae_skeleton_rebuild`。 |
| `ae_scene_element` | `list` 返回 BMD 的 10 类或 CSC 的 11 类节点。`add` 指定 `kind`，按类别补 `name` 或 `packId/assetPath`。相应面板可撤销、重做、改字段及切换变换工具。 |
| `ae_animation_frames` | v7/v8 文件上用 `atFrame/count` 删除、插入或替换区间。插入或替换从 `fromFrame` 读取，可指定 `donorPackId/donorPath`。替换可限定 `bones`。供体需同帧率、同骨架和相同骨序。生成新文件并逐帧核对位移和旋转。 |
| `ae_pack_action` | `activate/release/reload/unload` 切换可编辑包、释放、重载、卸载。`duplicate/rename/move` 操作文件，`exclude/include` 切换打包排除，`remove` 先保存并核对备份。 |

### 包文件树操作

`ae_pack_action` 需要 UI 和写权限，指定非游戏包 `packId` 和 `action`。切换或重载前保存修改并关闭关联标签。文件操作使用当前可编辑包的 `path`，复制、改名和移动再传包内完整 `targetPath`。改名只改文件名，移动只改目录，均保持扩展名，不自动更新其他资产引用。普通包的排除状态适用于当前载入的包，文件夹工程写入会立即落盘。`remove` 只接受普通包内的一项文件，要求交换权限及未用的 `backupFileName`，后缀必须为 `.bak`。恢复时先核对备份摘要，再用 `ae_import_asset` 导回原路径。不递归删除项目目录，不把只读参考包切成可写。

`ae_animpack_edit` 新增 `action=rename`，`newName` 为同扩展名的新内部路径，仅改名称，保留内层内容。`ae_data_inspect` 和 `ae_data_edit` 增加 TWUI 和多根 VFX 文档。多根结构通过外层节点定位，写回时去掉该节点。`ae_close_tab` 的 `closeReverted` 支持已完全撤销的 VFX，要求原始文件和当前序列化结果都与打开时的内容一致。另存副本不会自动清除原件的修改标记。无修改跟踪的标签仍需显式复核 `allowUntracked`。

## 示例

在本会话打开的 Kitbash 标签中，先用 `ae_kitbash_scene` 找到一个可编辑网格。按下列顺序调用 `ae_kitbash_selection`，然后用 `ae_viewport_camera` 聚焦。示例中的 ID 应替换为本次查询结果。

```json
{"tabId":"<tabId>","action":"faces","nodeId":"<nodeId>","ids":[0]}
```
```json
{"tabId":"<tabId>","action":"grow","weld":true}
```
```json
{"tabId":"<tabId>","action":"focus"}
```

修改贴图的红通道可先查询 `ae_editor_controls` 的 `/ViewModel`，若列表中 `/ViewModel/FormatRCheckbox` 允许 `set`，则向 `ae_editor_control` 发送以下预检。确认前检查旧值，修改后再查询控件。

```json
{"tabId":"<tabId>","action":"set","path":"/ViewModel/FormatRCheckbox","value":false}
```

## 核对范围与边界

| 源码标识的对应方式 | AE 命令数 | 如何理解 |
| --- | ---: | --- |
| 专用入口 | 125 | 有对应的业务工具或明确动作。不同编辑器可共用同一个工具。 |
| 面板入口 | 117 | 已列入适配范围。先查询实际控件路径，检查是否已载入数据和选中对象。 |
| 部分对应 | 231 | 有相关文件或对象操作，未逐一复现原按钮的全部行为。 |
| 保留 | 79 | 没有等价调用，含 42 个主程序标识和 18 个音频编辑器标识。 |

主程序保留项主要涉及外链、宿主升级、设置、窗口生命周期和诊断。音频编辑器保留项包括专用工程编译、转换、合并及路径选择。其他插件单独列出 6 项专用入口、4 项部分对应、5 项保留。事件处理函数另列，不并入命令数。

- [扫描脚本](scripts/audit_editor_api.py)对锁定的 AE 源码中编辑器、主程序、宿主、更新器、共享组件和 GameWorld 的 1,733 个 C#、XAML 文件提取命令、绑定和指定事件。运行 `python scripts/audit_editor_api.py --inventory .local/api.json --check-map MCP-2.3-commands.csv` 可检查嵌入表、命令遗漏、过时记录和无效工具名。宿主升级时审阅差异后才使用 `--update`。另核对了同机 BetterUI、BlenderControls 和 GitManager 的源码与实际加载状态。BetterUI 偏好由 `ae_plugin_configure` 处理。
- [CSV](MCP-2.3-commands.csv)按模块及源码标识列出 552 个 AE 命令候选，另列 60 个界面事件和 15 个同机插件命令候选。包含同名命令、内部执行类、通用绑定和条件编译入口。分类来自源码比对，不能将条目数视为独立功能数或实测通过率。面板入口须以运行中的对象和可用状态为准，专用入口采用业务参数，部分对应列明差异。事件行不模拟点击、拖放、键鼠或窗口操作。
- 运行时注册 22 个编辑器。源码还包含 `Twui_Editor`，其注册条件为 `Debugger.IsAttached`。正常启动时可改 TWUI 文件，无法请求宿主创建该调试视图。编辑器未加载文档、选项为空、格式不支持无损往返或命令不可执行时，工具会返回缺项或拒绝请求。
- 尚未逐项复现 AE 全局窗口与更新器、系统路径和外链、桌面剪贴板、WPF 原始输入、原生向导和私有历史。部分报告只有按包查询，涉及 Terry 工程、战役生成向导、专用音频工程编译和合并、CA 视频封装等没有等价完整输出。Git 仍限定目标仓库、快进合并和非强推。可调用动作与个人授权以实际配置为准。
- 模型和动作分步载入。若绑定动作时骨架不兼容，已经成功载入的模型可能保留，先用 `list` 查看。编辑器原生动作可能标记未保存。不要将调用成功当成每个子选项都改变的证据，应核对状态、回读和输出。多文件写入中断请按回执验证。保存后的游戏表现仍需在对应运行环境验证。
