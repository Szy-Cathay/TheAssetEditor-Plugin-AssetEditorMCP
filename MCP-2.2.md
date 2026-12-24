# AssetEditorMCP 2.2.0 使用指南

适配 AssetEditor 0.81.0。后续扩展参阅[2.3 编辑器指南](MCP-2.3.md)与[2.4 本地 Git 指南](MCP-2.4.md)。2.2 版有 113 个工具，包括[基础 80 项](TECHNICAL.md#工具清单)、[2.1 增加的 27 项](MCP-2.1.md)和下面 6 项。详见[实机验证记录](MCP-2.2-validation.md)。

启动 AE 后重新连接 MCP，先看 `ae_status` 和 `ae_get_capabilities`。服务端 `tools/list` 与宿主清单应一致。旧客户端若仍显示 107 项，请刷新连接。用 `ae_list_packs` 获取本次的 `packId`，不要沿用旧会话的标签和节点编号。

| 新工具 | 额外授权 | 适用场景 |
| --- | --- | --- |
| `ae_superview_tracks` | 界面、写入 | 编排 SuperView 模型、动画和时间轴 |
| `ae_viewport_capture` | 界面 | 从当前 AE 三维标签的原生渲染目标取 PNG |
| `ae_kitbash_shader` | 界面、写入 | 查询并修改所选网格可用的着色器参数，支持撤销 |
| `ae_soundbank_object` | 写入 | 查询 Wwise HIRC 对象、追踪子节点、修改可回写标量并另存 |
| `ae_plugin_market` | 界面、写入、交换目录 | 浏览官方目录，排队安装、更新、移除和取消插件变更 |
| `ae_git_action` | 界面、写入、交换目录 | 操作文件夹工程或交换目录内的 Git 仓库 |

带计划摘要的操作先省略 `confirm`。检查返回的计划、文件和副作用，经授权后用原参数加 `confirm=true`、`expectedSha256=planSha256` 再调用。源内容或状态已变时重新预检。超时后先查结果，避免重复写入。

## SuperView 和原生画面

1. 用 `ae_open_editor` 创建本会话专用的 `SuperView_Editor`，在当前活动标签调用 `ae_superview_tracks`。`action=list` 返回轨道、主轨标记、时间、帧号和可见状态。
2. `load` 设置主轨，`add` 增加模型轨。传入同一包的 `packId`、`meshPath`、`animationPath`。主轨还可传 `metaPath`、`persistentPath`。AE 的 META 编辑时间轴归主轨所有。
3. `edit` 和 `remove` 使用 `trackId`。`index` 从 0 起，`start`、`inPoint`、`outPoint` 用秒，`speed` 为正倍率。`translation` 和 `rotationDegrees` 均为三个分量。`loop` 控制循环，`visible` 控制可见性。主轨用 `load` 替换。编排作用于当前预览，关闭标签不会生成工程文件。
4. `seek` 加 `seconds` 定位，`play`、`pause` 控制编排时钟。使用 `ae_scene_playback` 的原生播放控制会停用编排时钟。再次使用轨道时钟可恢复编排。
5. 等待 AE 画完一帧后，调用 `ae_viewport_capture`，传 `tabId` 和 `size`（长边 128–768）。输出来自三维标签，包含 AE 已绘制的粒子、灯光、模型及地形标记。未加载的内容、编辑器采用的轮廓或占位物会原样反映在结果中。游戏内地形合成和最终画质需要单独验证。

追加模型轨的预检参数示例，替换尖括号中的实际值即可。

```json
{
  "action": "add",
  "tabId": "<本次 SuperView 标签>",
  "packId": "<资源包>",
  "meshPath": "<模型路径.wsmodel>",
  "animationPath": "<动作路径.anim>",
  "label": "Secondary",
  "translation": [0.5, 0, 0],
  "start": 0.25,
  "speed": 0.5,
  "outPoint": 2,
  "loop": true
}
```

## 材质与模型

- `ae_kitbash_shader` 先传 `tabId`、`nodeId`，读取 `plan.before`。将其中需要调整的完整字段名和值放入 `values`，保持原数据类型和数组长度。覆盖基础材质、染色、血迹、自发光及高级材质公开的布尔值、数值、向量、渐变和纹理槽。具体字段随渲染器和材质变化。可用返回的 `undoId` 撤销。
- 控件修改作用于标签。保存使用 `ae_kitbash_save_model`，有外部材质和自发光参数时优先另存为 `.wsmodel`。仅影响预览的开关无法保证写入游戏材质。着色器源码、任意第三方控件不在参数接口内。
- `ae_kitbash_merge` 统一处理 AE 对未指定挂点返回的空字符串与空值，仍校验真实挂点、动画矩阵、父节点、变换、骨架、顶点格式和材质。

## Wwise 容器

`ae_soundbank_inspect` 列出对象 ID。`ae_soundbank_trace` 按给定声库追踪事件、动作、声音、混音器、随机序列、切换、分层、对话树及部分音乐容器的引用。使用 `ae_soundbank_object`，传入 `packId`、`path` 和 `id`，按返回的 `pointer` 逐层读取。写入需要 `sourceSha256`、`pointer`、`value`、`targetPackId` 与新 `targetPath`。事件动作列表增删使用 `ae_soundbank_event`。

对象解码使用 AE 已知的 112、135、136 和 2147483784 布局。字段显示 `editable` 后还会做原记录逐字节往返、长度与写后解码检查。未识别的布局、不能无损回写的对象及需要重排结构的字段会拒绝改写。未提供的外部库可能留下未解析引用。

## 插件市场、配置和 Git

- `ae_plugin_market` 的 `browse` 查询官方列表，`pending` 查看已装和待处理项。`install`、`update`、`remove`、`cancel` 传 `pluginId`，`installZip` 传交换目录 ZIP 的 `fileName`。确认前核对作者、版本、依赖、来源和本地变更。正常安装由 AE 重启时应用。插件不能通过市场操作替换自己。
- 未配置交换目录时，调用 `ae_exchange_prepare` 预检再确认创建会话目录。传 `isolated=true` 可在其中测试市场和 `ae_plugin_configure`。市场的 `apply` 只允许隔离环境。隔离设置从默认值开始，每次确认都会生成独立的 JSON 快照。下次调用校验并重读上次快照。断开后磁盘文件保留，新的会话不会继承这些设置。普通配置会写入个人 AE 设置。
- `ae_git_action` 选择当前可编辑文件夹工程的 `packId`，或用 `repository` 指定交换目录下一级仓库名。`status`、`history`、`diff`、`branches` 用于查询。`init` 初始化，`stage` 和 `unstage` 用 `paths`，`commit` 提交全部已暂存文件并要求 `message`。`branch`、`tag`、`switch`、`merge` 传 `name`。`fetch`、`pull`、`push` 使用已配置的命名远端，默认 `origin`。合并和拉取只允许快进，推送当前分支且不强推。注意核对本地仓库、钩子和目标远端，获得对应授权后再确认。若返回 `reloadProject=true`，需在 AE 重新加载工程。
