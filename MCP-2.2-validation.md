# AssetEditorMCP 2.2.0-test.3 实机验证记录

**2026-12-24，113 / 113 个工具通过。** 按安装版的工具名统计。共 10 组、463 次成功调用，其中 114 次带 `confirm=true`，13 次返回 PNG。重复调用包含预检、执行和回读。每个工具至少完成一个真实场景，未穷举所有输入、全部资源格式或第三方插件。

- 构建为 `AssetEditorMCP-2.2.0-test.3.zip`，ZIP SHA-256 为 `A855EA31F56DEA91ECA8861E475E4677E8AB64A3DFA2CE8792F65E0DE63B0D18`。安装后逐一比较 ZIP 和本机插件目录中的 15 个文件，字节全部一致。插件清单与服务自报版本均为 `2.2.0`，测试编号由 ZIP 文件名及摘要区分。
- 宿主为本机实际安装的 AssetEditor 0.81.0，进程 43852，游戏为 Warhammer III。通过新启动的 stdio 客户端连接已安装的 MCP 服务，固定进程号，逐组检查 `tools/list` 与 `ae_get_capabilities` 一致。宿主报告 113 项均已授权，22 个注册编辑器均有文件或空白打开入口。游戏包只读，索引包含 747023 个文件。
- 测试实例运行在独立 Windows 桌面，未切换用户桌面或发送键鼠输入。宿主读取原有 AE 配置。写入使用测试包、会话交换目录、隔离的插件配置和安装器，以及本地临时 Git 仓库。播放仅使用全零 PCM16 WAV。结束前标签为零，未保存编辑和待保存包均为零。测试实例已正常退出。已移除 AE 自动写入的三条本轮 readback.pack 最近记录，其他设置字段保持不变。
- 默认构建测试 103 项全部通过，另行运行的 `ExternalMcpClients` 和 `IsolatedExchangeFolder` 均通过。Python 与 TypeScript SDK 分别识别到 113 项。自动测试和桌面宿主实测分别计数。
- 下面的次数来自本机 `.local/v211/live_*.jsonl` 中列出的十组记录，按 `tool` 汇总，排除早期构建、排障脚本及额外人工查询。逐组对照成功日志和最终断言，合并后的工具名集合与安装版清单完全相同。本地汇总为 `.local/v211/verified3.json`。

## 实测场景

| 场景 | 本地记录名 | 成功调用 | 结果 |
| --- | --- | ---: | --- |
| 工程与配置 | `live_data` | 53 | 通过 |
| 模型编辑 | `live_ui` | 44 | 通过 |
| 资源扩展 | `live_more` | 50 | 通过 |
| 网格合并 | `live_model` | 52 | 通过 |
| 资源读写 | `live_assets` | 77 | 通过 |
| 轨道 | `live_tracks` | 41 | 通过 |
| 原生画面与市场 | `live_views` | 50 | 通过 |
| 管理 | `live_admin` | 57 | 通过 |
| 容器追踪 | `live_wwise` | 8 | 通过 |
| 容器回写 | `live_roundtrip` | 31 | 通过 |

## 重点结果与边界

- **SuperView**　双轨在 1.25 秒分别显示第 10、25 帧，继续播放再暂停为第 17、39 帧。验证了重排和移除。主轨管理 META，预览编排未另存为工程。
- **原生画面**　检查了 8 张由 AE 渲染目标输出的 PNG。火把可见火焰，烟迹较暗，大型火焰样本局部过曝。堡垒可见建筑、岩石及灯光辅助线。岩石地形和地形孔洞样本只返回 AE 的包围框或轮廓，另一个预制件只显示坐标轴。没有验证游戏内最终地形或连续动画的视觉效果。双轨与模型预览使用单独的身体部件。
- **材质和模型**　实测透明开关、撤销、LOD 材质同步与四级模型另存。部分着色器属性仅供 AE 预览。复制网格的空挂点兼容问题已修正，真实不同挂点仍拒绝合并。
- **Wwise**　对游戏库 `battle_vo_orders_3319462340__core.bnk` 的随机序列容器 340281730 修改 `LoopCount`，从 1 到 2。对混音器 132959857 修改 `OverrideAttachmentParams`，从 0 到 1。分别反向另存，两份还原文件的完整 SHA-256 均与原库相同。未识别或无法无损回写的对象保留限制。
- **插件**　官方目录本轮返回 5 项。用隔离目录测试 hello 安装、更新流程及移除，另测 BetterUI 本地 ZIP 和取消。更新流程使用当时官方提供的版本，未验证跨版本迁移。用独立设置快照验证 BetterUI 字体、BlenderControls 导航和启停。未把测试插件或这些设置写进用户的实际插件配置。
- **Git**　15 种操作均在临时工作库和本地裸库测试。推送后核对提交相同。未访问个人远端，未测试网络认证、冲突解决或非快进合并。
- 工具参数、权限、写入前复核及格式限制见[使用指南](MCP-2.2.md)。

## 逐项结果

| 序号 | 工具 | 次数 | 结果 | 验证内容 |
| ---: | --- | ---: | --- | --- |
| 1 | `ae_animation_batch_export` | 2 | 通过 | 批量导出原动作和修改副本，核对两份文件内容不同 |
| 2 | `ae_animation_keyframes` | 2 | 通过 | 修改测试副本的两帧位移并插值，中间帧读数 0.05 |
| 3 | `ae_animation_retarget` | 2 | 通过 | 将 humanoid01e 动作重定向到 humanoid01，写入测试包 |
| 4 | `ae_animation_rider` | 2 | 通过 | 使用坐骑动作和挂点生成同步骑乘动作 |
| 5 | `ae_animation_sample` | 2 | 通过 | 读取原动作与副本骨骼通道，校验插值 |
| 6 | `ae_animation_trim` | 2 | 通过 | 截取第 10 至 14 帧并另存 |
| 7 | `ae_animpack_edit` | 2 | 通过 | 移除条目 0 后写入新动作包 |
| 8 | `ae_animpack_entries` | 2 | 通过 | 索引 324150873 字节动作包，返回 33303 个条目 |
| 9 | `ae_asset_info` | 22 | 通过 | 获取资产摘要、可用编辑器并校验源文件未变 |
| 10 | `ae_audio_convert` | 2 | 通过 | 将游戏 WEM 转成降低 3 dB 的 WAV 副本，未播放该素材 |
| 11 | `ae_audio_inspect` | 1 | 通过 | 读取游戏 WEM 元数据和摘要 |
| 12 | `ae_audio_play` | 3 | 通过 | 预检、播放半秒全零 PCM16、停止，未更改系统音量 |
| 13 | `ae_bmd_inspect` | 1 | 通过 | 读取预制件中的特效条目 |
| 14 | `ae_bmd_move` | 2 | 通过 | 修改特效位置，另存 BMD |
| 15 | `ae_check_model_dependencies` | 1 | 通过 | 查询游戏 WSModel 的依赖报告 |
| 16 | `ae_close_tab` | 13 | 通过 | 关闭本会话测试标签，验证正常及完全撤销后关闭 |
| 17 | `ae_copy_asset` | 1 | 通过 | 在测试包内复制文本资源 |
| 18 | `ae_create_pack` | 5 | 通过 | 新建空白测试包，校验可编辑目标 |
| 19 | `ae_csc_edit` | 2 | 通过 | 修改焦点坐标并另存场景 |
| 20 | `ae_csc_inspect` | 1 | 通过 | 读取战役复合场景 |
| 21 | `ae_data_edit` | 2 | 通过 | 通过字段路径将场景元素结束时间从 5 改为 4.5，复查原件 |
| 22 | `ae_data_inspect` | 3 | 通过 | 按 JSON 指针读取原件和副本 |
| 23 | `ae_editor_capabilities` | 2 | 通过 | 读取 SuperView 的启动能力 |
| 24 | `ae_editor_state` | 12 | 通过 | 核对标签归属、关闭条件和撤销状态 |
| 25 | `ae_exchange_prepare` | 14 | 通过 | 预检、创建会话专用交换目录并核对隔离状态 |
| 26 | `ae_export_asset` | 2 | 通过 | 导出 WEM 和原始片段到交换目录 |
| 27 | `ae_get_capabilities` | 10 | 通过 | 每个会话核对 AE 清单与服务工具名完全一致 |
| 28 | `ae_git_action` | 34 | 通过 | 在临时工作库和本地裸库运行全部 15 种操作，核对分支提交一致 |
| 29 | `ae_git_status` | 1 | 通过 | 读取 GitManager 当前面板状态 |
| 30 | `ae_gltf_export` | 2 | 通过 | 从游戏 WSModel 导出静态 GLB |
| 31 | `ae_gltf_export_rigged` | 2 | 通过 | 导出含骨骼、动作、材质和贴图的 15021672 字节 GLB |
| 32 | `ae_gltf_import` | 2 | 通过 | 将静态 GLB 回导为新 RMV2 |
| 33 | `ae_gltf_import_rigged` | 2 | 通过 | 预检无警告，回导 6 项输出并打包校验 |
| 34 | `ae_gltf_inspect` | 1 | 通过 | 检查蒙皮、贴图、动作、材质均存在 |
| 35 | `ae_import_asset` | 6 | 通过 | 将 META、BNK、WAV、PNG 等样本导入测试包 |
| 36 | `ae_import_into_tab` | 1 | 通过 | 向 Kitbash 导入头部模型作为参考对象 |
| 37 | `ae_inspect_asset` | 1 | 通过 | 从 WSModel 解析几何资源路径 |
| 38 | `ae_kitbash_animation` | 4 | 通过 | 载入并播放动作，定位第 12 帧，预览后停止 |
| 39 | `ae_kitbash_copy` | 2 | 通过 | 从参考模型复制网格并再次复制 |
| 40 | `ae_kitbash_edit_faces` | 2 | 通过 | 分离面 0 并撤销，核对几何摘要恢复 |
| 41 | `ae_kitbash_edit_vertices` | 2 | 通过 | 移动顶点 0 并撤销，核对几何摘要恢复 |
| 42 | `ae_kitbash_generate_lods` | 1 | 通过 | 新增三级远景，另存时共有四级 |
| 43 | `ae_kitbash_geometry` | 5 | 通过 | 读取几何摘要并核对顶点骨骼索引 |
| 44 | `ae_kitbash_material` | 2 | 通过 | 回读着色器修改后的透明开关 |
| 45 | `ae_kitbash_merge` | 1 | 通过 | 合并两份同源无挂点网格，校验顶点数翻倍并撤销 |
| 46 | `ae_kitbash_objects` | 1 | 通过 | 对网格进行分组并撤销 |
| 47 | `ae_kitbash_pin` | 2 | 通过 | 使用另一网格的顶点 0 进行吸附预检和确认 |
| 48 | `ae_kitbash_preview` | 1 | 通过 | 获取暂停姿势的 512 像素 PNG，人工复核 |
| 49 | `ae_kitbash_redo` | 1 | 通过 | 重做变换并再次撤销 |
| 50 | `ae_kitbash_save_model` | 2 | 通过 | 将四级模型另存为 WSModel，每级网格数为 4、4、3、3 |
| 51 | `ae_kitbash_scene` | 5 | 通过 | 查询主模型、参考网格和可见性，撤销后核对节点 |
| 52 | `ae_kitbash_select` | 1 | 通过 | 选中主网格 |
| 53 | `ae_kitbash_set_material` | 1 | 通过 | 切换透明开关，随后跨 LOD 同步 |
| 54 | `ae_kitbash_set_weights` | 2 | 通过 | 修改单顶点权重并核对撤销后摘要 |
| 55 | `ae_kitbash_shader` | 3 | 通过 | 读取 20 个控件，切换 UseAlpha，回读并撤销 |
| 56 | `ae_kitbash_skin` | 5 | 通过 | 读取蒙皮并核对撤销前后摘要 |
| 57 | `ae_kitbash_skin_wrap` | 2 | 通过 | 执行邻近三角形蒙皮预检和确认 |
| 58 | `ae_kitbash_surface` | 2 | 通过 | 改 UV 并重算法线与切线，核对撤销 |
| 59 | `ae_kitbash_sync_material` | 2 | 通过 | 将透明开关同步到三个 LOD，核对结果数 |
| 60 | `ae_kitbash_transform` | 1 | 通过 | 平移模型并完成撤销、重做 |
| 61 | `ae_kitbash_undo` | 17 | 通过 | 撤销几何、材质、蒙皮和对象编辑 |
| 62 | `ae_kitbash_weight_rows` | 2 | 通过 | 两个顶点分别写入不同权重并读取第二个顶点验证 |
| 63 | `ae_list_editors` | 2 | 通过 | 列举 22 个已注册编辑器并复查打开入口 |
| 64 | `ae_list_packs` | 16 | 通过 | 获取游戏包和测试包，检查待保存状态 |
| 65 | `ae_list_plugins` | 2 | 通过 | 查询已加载插件，含配套插件 |
| 66 | `ae_list_tabs` | 2 | 通过 | 读取测试前标签列表 |
| 67 | `ae_load_pack` | 1 | 通过 | 加载另存副本，核对只读状态和 23 个文件 |
| 68 | `ae_meta_edit` | 2 | 通过 | 增加 IMPACT_POS 事件后回读条目数 |
| 69 | `ae_meta_inspect` | 2 | 通过 | 对比原件和另存 META 的事件列表 |
| 70 | `ae_model_rerig` | 2 | 通过 | 显式重映射骨骼并另存 RMV2 |
| 71 | `ae_open_asset` | 10 | 通过 | 以 Kitbash、特效和预制件编辑器打开指定资源 |
| 72 | `ae_open_editor` | 3 | 通过 | 新建空白 Kitbash、特效和 SuperView 标签 |
| 73 | `ae_pack_report` | 1 | 通过 | 查询测试包统计及分页内容 |
| 74 | `ae_plugin_configure` | 20 | 通过 | 隔离写入并重读两款插件的设置，切换启用状态并核对实际个人设置未变 |
| 75 | `ae_plugin_market` | 32 | 通过 | 查询官方目录，隔离安装、更新、移除示例插件及本地 ZIP，验证取消和应用 |
| 76 | `ae_project_copy` | 2 | 通过 | 按预检清单批量复制文件 |
| 77 | `ae_project_verify` | 1 | 通过 | 核对复制回执已完整 |
| 78 | `ae_read_bytes` | 1 | 通过 | 读取测试文本前 8 字节 |
| 79 | `ae_read_text` | 1 | 通过 | 读取中文测试文本并核对替换结果 |
| 80 | `ae_replace_text` | 1 | 通过 | 按源摘要将 ABC 替换成 DEF |
| 81 | `ae_resolve_asset` | 1 | 通过 | 解析 WSModel 并确认来源为游戏包 |
| 82 | `ae_save_pack` | 5 | 通过 | 保存测试包和另存副本，核对待保存状态 |
| 83 | `ae_scene_playback` | 5 | 通过 | 操作 VFX 播放及定位，暂停 SuperView 编排时钟 |
| 84 | `ae_scene_preview` | 1 | 通过 | 在三维标签生成并检查模型 PNG |
| 85 | `ae_search_assets` | 2 | 通过 | 搜索游戏动作包并选取大小样本 |
| 86 | `ae_select_tab` | 1 | 通过 | 选中测试 Kitbash 标签 |
| 87 | `ae_skeleton_edit` | 2 | 通过 | 修改根骨骼位移，另存配对文件 |
| 88 | `ae_skeleton_inspect` | 2 | 通过 | 查询原骨架与重建副本 |
| 89 | `ae_skeleton_rebuild` | 2 | 通过 | 重建为三根骨骼，回读确认数量 |
| 90 | `ae_soundbank_event` | 2 | 通过 | 测试库事件写入动作 123，追踪验证 |
| 91 | `ae_soundbank_extract` | 2 | 通过 | 提取 WEM 并对比源文件摘要 |
| 92 | `ae_soundbank_extract_raw` | 2 | 通过 | 提取非 RIFF 原始片段并逐字节比对 |
| 93 | `ae_soundbank_inspect` | 3 | 通过 | 读取样本库和游戏库的 HIRC 目录 |
| 94 | `ae_soundbank_object` | 18 | 通过 | 修改动作 ID 与两种真实容器字段，逆向修改后整库摘要一致 |
| 95 | `ae_soundbank_trace` | 3 | 通过 | 追踪事件、随机序列容器和混音器引用 |
| 96 | `ae_status` | 19 | 通过 | 核对 AE 进程、插件版本、打开标签和未保存状态 |
| 97 | `ae_superview_tracks` | 18 | 通过 | 主轨载入，副轨新增、重排、变速、定位、播放、暂停和移除 |
| 98 | `ae_texture_compress` | 4 | 通过 | 压缩基础颜色和法线两种 DDS，分别回读 10 级 mip |
| 99 | `ae_texture_convert` | 2 | 通过 | 将 PNG 转为 DDS 并写入测试包 |
| 100 | `ae_texture_preview` | 2 | 通过 | 解码预览两种压缩纹理并核验 mip 数 |
| 101 | `ae_vfx_edit` | 2 | 通过 | 修改风力系数并保存到 vfx 目录下的新 XML |
| 102 | `ae_vfx_inspect` | 1 | 通过 | 查询火焰特效的生效参数 |
| 103 | `ae_viewport_capture` | 8 | 通过 | 读取 8 帧原生 PNG，检查粒子、地形标记、灯光与双轨模型 |
| 104 | `ae_vmd_composition` | 1 | 通过 | 查询测试 VMD 当前组合 |
| 105 | `ae_vmd_edit` | 2 | 通过 | 将节点概率修改为 0.75，另存副本 |
| 106 | `ae_vmd_issues` | 1 | 通过 | 检查测试组合的引用问题 |
| 107 | `ae_vmd_preview` | 1 | 通过 | 对测试组合生成并核看 320 像素模型 PNG |
| 108 | `ae_vmd_save_composition` | 2 | 通过 | 将所选组合另存为新 VMD |
| 109 | `ae_vmd_tree` | 1 | 通过 | 解析测试组合并确认 3 个节点 |
| 110 | `ae_workflow_build` | 4 | 通过 | 先验证 2 个文件，再独立构建并验证 8 个文件 |
| 111 | `ae_workflow_inspect` | 3 | 通过 | 核对工程清单及保存前后摘要 |
| 112 | `ae_workflow_run` | 2 | 通过 | 批量完成 CSC 时长调整和 BMD 移动 |
| 113 | `ae_write_text` | 2 | 通过 | 写入带中文的测试文本和测试 VMD |
