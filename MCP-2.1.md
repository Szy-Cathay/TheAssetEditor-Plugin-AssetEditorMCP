# AssetEditorMCP 2.1.0 测试指南

> 本页保留 2.1.0 的功能与测试边界。后续扩展见 [2.2 指南](MCP-2.2.md)。

本版使用 AE 0.81.0，包含 107 个工具。以下列出 27 个新增工具。原有工具见[技术手册](TECHNICAL.md#工具清单)。版本和权限以 `ae_status`、`ae_get_capabilities` 为准。界面打开情况与写权限分开判断。

## 从旧版切换

- 备份原插件，在 AE 退出后安装同一 ZIP 中的插件和 stdio 服务。重新连接客户端后核对工具数，旧服务仍会报告 80 项。客户端长任务的 `tool_timeout_sec` 建议为 990。新生成的 Codex 配置已使用这个值。不会自动改写已有客户端配置。
- `ae_exchange_prepare` 可在缺少全局交换目录时预检并创建会话专用目录。需要写入和交换权限。输出文件在断开后保留，重新连接产生新的会话。跨会话传递文件时建议使用 AE 配置的固定交换目录。
- 大工程按页读取，写入核对全部内容。`ae_workflow_inspect` 首次传 `packId`，后续带 `snapshot` 和 `offset`。`ae_workflow_build` 可以使用 `manifestSha256` 和新的 `fileName`。默认阻止未解析依赖。只有复核后确实接受风险才加 `allowDependencyIssues=true`，确认时保持参数一致。输出重新打开后核对资源数量和逐文件摘要。
- 对已经有磁盘路径的普通包，`ae_workflow_build` 或带新 `fileName` 的 `ae_save_pack` 写入独立副本，返回 `detachedCopy=true`。副本包括包内待保存文件，原包路径、磁盘内容和待保存状态保持不变。需要保存回当前包时，用 `ae_save_pack` 并省略 `fileName`。新包第一次保存会绑定输出路径。
- 需要预检的写操作先省略 `confirm`。复核来源、目标、影响和返回的 `planSha256`，再带相同参数、`confirm=true`、`expectedSha256=planSha256` 调用。源摘要用相应读取工具的 `sourceSha256` 或 `ae_asset_info.sha256`。文件夹工程写入立即落盘。实际修改未保存的模型时，使用返回的 `undoId` 撤销。
- `ae_close_tab` 对没有修改跟踪的标签增加 `allowUntracked`。仅限当前会话自己创建、文件集合未变，且有 UI 和写权限的标签。先查看 `ae_editor_state.canCloseUntracked`，确认可以放弃未报告的修改再关闭。已知未保存的修改默认阻止关闭。
- AE 0.81.0 对已全部撤销的 Kitbash 标签仍可能报告修改。先读 `ae_editor_state`。仅 `canCloseReverted=true` 时，原会话可带 `closeReverted=true` 和 `confirm=true` 请求关闭。必须有 UI 和写权限，打开时无改动，此后仅本会话做过编辑并已全部撤销，文件集合不变。期间手工编辑、保存或其他会话写入会使该选项失效。关闭失败时保留修改标记。

## 模型、骨架和交换

| 工具 | 用途与条件 |
| --- | --- |
| `ae_kitbash_weight_rows` | 为同一网格的每个指定顶点独立设骨骼索引和权重。按源顶点格式归一为 255 个单位。 |
| `ae_kitbash_skin_wrap` | 从同骨架供体最近三角形插值。支持顶点子集和最大距离。输入应在绑定空间对齐。 |
| `ae_kitbash_pin` | 整网格复制供体指定顶点的影响，采用对应顶点格式并重置枢轴。可先绑定再做逐顶点转移。 |
| `ae_model_rerig` | 已保存 RMV2 依名称和显式映射重绑全部 LOD。未映射的使用中骨骼会报错。 |
| `ae_skeleton_rebuild` | 按目标顺序提交骨骼表，生成骨架和逆绑定矩阵。复制局部变换，改变父级会改变世界变换。旧动作和模型须另行映射。 |
| `ae_kitbash_surface` | 逐点位置、UV、UV1、法线，整网格法线及切线重建，最近表面拟合和暂停姿态烘焙。烘焙保留权重，停止播放查看。 |
| `ae_kitbash_objects` | AE 盒体、平面、球体需要一个材质模板网格。支持同级分组、解组、改枢轴和删除整网格。需显式确认。 |
| `ae_gltf_export_rigged` | 从 WSModel 或 RMV2 输出内嵌 GLB。`animationPaths` 按当前有效路径解析。材质转换可能在系统临时目录留下中间 PNG。 |
| `ae_gltf_import_rigged` | AE 原生导入器预生成全部文件，再按清单确认写入。检查 `steps` 中的警告。保留游戏骨架标记，外部骨架可指定新名称。 |
| `ae_texture_compress` | AE 原生 BC 压缩和完整 mip 链。WH3 的 BaseColour 和 MaterialMap 用 BC1，Normal 和 Mask 用 BC3。可选择特殊贴图通道转换。 |

RMV2 仍受单网格索引、半精度、顶点权重格式限制。绑定信息和着色器需要外部文件时另存 WSModel。保留未修改的建筑混合材质引用，编辑该材质副本后应更新引用。静态 GLB 接口继续用于纯几何。骨架和贴图往返不承诺字节相同。

## 动画、场景和资源数据

| 工具 | 用途与条件 |
| --- | --- |
| `ae_meta_inspect`、`ae_meta_edit` | 读取、修改、复制、移动、新增或移除 META 事件。保留未知布局，修改使用当前顺序的索引。 |
| `ae_animation_keyframes` | v7/v8 骨架局部关键帧，平移线性插值，旋转四元数球面插值。回读校验全帧。 |
| `ae_kitbash_animation` | 按 `load`、`play`、`pause`、`seek`、`stop`、`status` 控制时间轴。`seek` 使用从零开始的帧号。 |
| `ae_animation_batch_export` | 按列表导出原始动作并回读，文件名须互异。磁盘异常时检查已完成的文件。 |
| `ae_scene_playback` | 控制 VFX、CSC 和已加载的 SuperView 轨道，定位用秒。速度控制仅适用于 VFX。 |
| `ae_scene_preview` | 输出当前可见 RMV 网格的离屏 PNG。未合成原生粒子、地形、灯光和界面叠层。 |
| `ae_data_inspect`、`ae_data_edit` | 分层浏览和另存 BMD、战役动画 BIN v3、音乐 DAT、音频与音乐工程、VFX XML、材质 XML 及 CSC。 |

`ae_data_inspect` 从空 `pointer` 开始，按返回的 JSON Pointer 查看下一层。`ae_data_edit` 的 `changes` 示例为 `[{"pointer":"/Elements/0/Position/0/Keys/1/Value","value":0.25}]`。先按实际数据确认该键存在。数组另支持 `append`、`insert`、`remove`，移除传 `value=null`。CSC 只改已有字段和关键帧，音乐 DAT 只改常量和初始值。XML 重写可能改变空白、声明和编码。CSC 的 `normalized=true` 表示 AE 规范化了二进制布局。先比对未编辑时的字段和再次编码结果，写后重新解析核对。

## 音频、报告和插件

| 工具 | 用途与条件 |
| --- | --- |
| `ae_soundbank_trace` | 跨指定 BNK 追踪直接 Event、Action、Sound 和 DIDX 引用。复杂容器、未选中的库和未知布局可能止于未解析节点。 |
| `ae_soundbank_event` | 对可识别的现代事件布局修改动作 ID 列表。按新文件写入，外部引用需要单独检查。 |
| `ae_soundbank_extract_raw` | 保留 DIDX 原始片段，包括非 RIFF。片段可能无法单独播放。 |
| `ae_audio_play` | 本机 PCM16 WAV 和可解码的 Wwise V132 WEM 试听。默认只校验，`play` 加确认才出声，`stop` 停止。 |
| `ae_pack_report` | 逐包统计、分页明细、UTF-8 和 UTF-16LE 字面内容搜索。数据库用 `ae_search_assets`。 |
| `ae_plugin_configure` | 已安装且允许开关的插件下次启动生效。支持 BetterUI 外观、BlenderControls 导航设置的预检和确认。提交会保存 AE 设置。 |
| `ae_git_status` | 查询 GitManager 面板，可请求刷新。没有增加提交、推送或仓库改写入口。 |

## 验证边界

- [生产场景测试](Test.AssetEditorMCP/ProductionTests.cs) 包含工程副本、模型、关键帧、META、结构化资源和配套插件。需要真实素材的用例必须另行指定，默认测试不读取个人工程。
- [Blender 验证](Test.AssetEditorMCP/Clients/blender_rig.py) 使用工厂配置、后台和离线模式。验证网格、顶点组、骨架、动作与内嵌贴图，回导后核对生成文件。
- 仍需在 AE 或游戏中验收复杂效果。尚未覆盖 SuperView 任意轨道编排、全部 Wwise 容器、原生粒子与地形合成渲染、每一种着色器图形控件、在线插件市场操作和 Git 写操作。输出受宿主编码器、可用内存、每条管道消息 2 MiB 和访问授权约束。
