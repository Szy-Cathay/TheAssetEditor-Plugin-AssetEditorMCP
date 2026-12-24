# AssetEditorMCP 2.3.0-test.7 实机测试记录

2026-12-24，安装版 **124 / 124 个工具通过**。22 组共 1304 次成功调用，其中 349 次携带 `confirm=true`。每组检查 `tools/list` 与 `ae_get_capabilities` 的名称集合完全一致，每个工具都实际执行过。计数包含发现、查询、预检、写入、复核和还原。工具覆盖不表示每种参数或源码命令都单独测试过。

- 安装包 `AssetEditorMCP-2.3.0-test.7.zip` 的 SHA-256 为 `DFD45B7C19F547AC249FF04560720936DB97E97AE07CFA616F9630994671C468`。安装目录 15 个文件逐字节匹配。默认构建测试 107 项通过。另行运行 Python、TypeScript 客户端和隔离交换目录测试均通过。
- 本机 AssetEditor 0.81.0，PID 26416，Warhammer III 只读索引 747,023 项。安装版 stdio 服务固定连接该隔离实例。宿主加载现有配置和实际插件，测试进程另加只对它生效的启动保护，禁止回写个人设置。没有切换用户桌面或模拟键鼠。只写测试包、会话交换目录、临时配置、隔离插件目录及本地裸库。播放验证使用静音 WAV。
- 旧构建、排查脚本和退出检查未计入统计。本地汇总在 `.local/v230/verified7.json`，各组对应 `.local/v230/live_<组名>.jsonl` 和同名日志。视口图片用于核对原生输出，未作连续动画、美术质量、真实外部远端、个人项目或游戏内验收。
- [接口说明](MCP-2.3.md)及[源码命令边界](MCP-2.3-commands.csv)列明未直接开放、条件可用和部分支持的操作。

## 通过条件及未验收项

- 在同一个安装版宿主实例上检查每组进程号、版本与注册清单。将成功调用中的工具名去重后，与服务清单取差集。下方逐工具表的次数包含各组重复调用的状态及能力查询。
- 网格拆分把一个 12,434 面的网格分为 210 个连通部分，三角形总数不变。静态姿势副本回读为 `Static`，撤销后核对 LOD 0 网格 ID 及顺序。四种选择组合模式都已实际调用。
- 普通包内的 10 种 `ae_pack_action` 操作已实测。删除前核对临时备份摘要，释放、重新启用和重载后复核源文件，再卸载。未对用户工程、真实远端或个人插件队列做破坏性验证。这个用例未在真实文件夹工程重做。
- 动作和逆矩阵的原生文本预览器不支持生成二进制，已回读它们导出的两个 UTF-8 文本文件。音乐和音频工程标签仅验证打开和控件发现，没有用个人工程验收其快照。
- 负向构建用例包含跨会话写入、过期预检、目标同名、路径越界、非公开成员、未适配命令和未撤销修改的关闭保护。

## 原生视口观察

双轨画面中可见两份模型。城堡模型和灯光线框、地形标记、烟迹及火焰均有画面。`cine_large_fire_smoke.xml` 默认相机距离 10 时大面积过曝，改成 40 和 120 并提高观察目标后可见烟柱，火焰中心仍过曝。`bloodfall_01.bmd` 能读到两条特效引用，默认镜头只看到坐标轴，未确认引用特效在该预制体中正确显示。以上限制不影响 PNG 返回及参数回读，不能据此认定游戏内表现正确。

## 场景与证据

| 测试组 | 记录名 | 成功调用 |
| --- | --- | ---: |
| 宿主和注册表 | `catalog` | 27 |
| 工程与配置 | `data` | 53 |
| 模型编辑 | `ui` | 44 |
| 资源扩展 | `more` | 50 |
| 包切换、重载和条目操作 | `pack` | 31 |
| 动画包改名、骨架另存和 VFX 参照 | `extended` | 30 |
| 文件转换及原生文档另存 | `copies` | 45 |
| 选择、相机及网格整理 | `lower` | 93 |
| 模型槽位和帧段 | `bind` | 52 |
| 场景、粒子和文本编辑 | `panels` | 99 |
| 文件面板和子对象 | `details` | 60 |
| 注册编辑器及三维渲染参数 | `extras` | 128 |
| 专属控件和 TWUI | `special` | 97 |
| 网格合并 | `model` | 52 |
| 资源读写及重开 | `assets` | 77 |
| SuperView 轨道 | `tracks` | 41 |
| 原生画面与官方示例插件 | `views` | 50 |
| 隔离的市场和 Git 操作 | `admin` | 57 |
| Wwise 容器追踪 | `wwise` | 8 |
| 声库写回与逆操作 | `roundtrip` | 31 |
| BMD 与 CSC 逐类新增和撤销 | `elements` | 164 |
| 预制体引用核对和粒子镜头复测 | `framing` | 15 |

## 编辑器

下表记录在本机真正打开的标签。根目录项数包括数据字段、子面板、命令以及只读项，随文件和选中状态变化。渲染参数通过表示修改后已对比并恢复。破折号表示没有向该编辑器声明这个接口。

| 注册 ID | 根目录项 | 相机和渲染 | 槽位载入 | 声明可另存格式 |
| --- | ---: | --- | --- | --- |
| `XML_VariantMesh_Editor` | 3 | — | — | original |
| `XML_Editor` | 3 | — | — | original |
| `AnimationPack_Editor` | 8 | — | — | .animpack |
| `XML_Anim_Editor` | 3 | — | — | .txt |
| `XML_InvBoneEditor` | 3 | — | — | .txt |
| `AnimationBatchExporter_Editor` | 4 | — | — | — |
| `Audio_Editor` | 14 | — | — | .aproj |
| `AudioExplorer_Editor` | 13 | — | — | — |
| `Kitbash_Editor` | 17 | 通过 | — | — |
| `Meta_Editor` | 13 | — | — | .meta |
| `SuperView_Editor` | 39 | 通过 | — | — |
| `Texture_Editor` | 2 | — | — | — |
| `MountTool_Editor` | 21 | 通过 | 通过 | — |
| `AnimationKeyFrame_Editor` | 43 | 通过 | 通过 | .anim |
| `VisualSkeletonEditor` | 34 | 通过 | 通过 | .anim |
| `AnimationRetarget_Editor` | 10 | 通过 | 通过 | — |
| `BMD_Editor` | 28 | 通过 | — | .bmd |
| `Csc_Editor` | 42 | 通过 | — | .csc |
| `Vfx_Editor` | 65 | 通过 | 通过 | .xml |
| `XML_CampaginBin_Edtior` | 10 | — | — | .bin |
| `MusicDat_Editor` | 11 | — | — | — |
| `MusicProject_Editor` | 34 | — | — | .mproj |

## 场景节点

每项都经过新增、原生序列化、目标摘要比对和撤销。测试名称和路径只用于验证文件结构，声音与特效引用的游戏效果未验收。

- `BMD_Editor`　Prop、Decal、Csc、Vfx、Sound、PolyMesh、PointLight、SpotLight、LightProbe、TerrainHole。
- `Csc_Editor`　Model、VariantModel、RootRef、Prefab、Animation、Vfx、Sfx、PointLight、SpotLight、Camera、Locator。

## 逐工具结果

| 序号 | 工具 | 次数 | 结果 | 验证内容 |
| ---: | --- | ---: | --- | --- |
| 1 | `ae_animation_batch_export` | 2 | 通过 | 批量导出原动作和修改副本，核对两份文件内容不同 |
| 2 | `ae_animation_frames` | 6 | 通过 | 插入、移除和按骨骼替换 4 帧，逐个核对产物摘要 |
| 3 | `ae_animation_keyframes` | 2 | 通过 | 修改测试副本的两帧位移并插值，中间帧读数 0.05 |
| 4 | `ae_animation_retarget` | 2 | 通过 | 将 humanoid01e 动作重定向到 humanoid01，写入测试包 |
| 5 | `ae_animation_rider` | 2 | 通过 | 使用坐骑动作和挂点生成同步骑乘动作 |
| 6 | `ae_animation_sample` | 2 | 通过 | 读取原动作与副本骨骼通道，校验插值 |
| 7 | `ae_animation_trim` | 2 | 通过 | 截取第 10 至 14 帧并另存 |
| 8 | `ae_animpack_edit` | 4 | 通过 | 另存移除条目的动作包。独立改名并对比 50 项摘要 |
| 9 | `ae_animpack_entries` | 4 | 通过 | 索引 324150873 字节动作包，返回 33303 个条目 |
| 10 | `ae_asset_info` | 60 | 通过 | 获取资产摘要、可用编辑器并校验源文件未变 |
| 11 | `ae_audio_convert` | 2 | 通过 | 将游戏 WEM 转成降低 3 dB 的 WAV 副本，未播放该素材 |
| 12 | `ae_audio_inspect` | 1 | 通过 | 读取游戏 WEM 元数据和摘要 |
| 13 | `ae_audio_play` | 3 | 通过 | 预检、播放半秒全零 PCM16、停止，未更改系统音量 |
| 14 | `ae_bmd_inspect` | 2 | 通过 | 读取预制件中的特效条目 |
| 15 | `ae_bmd_move` | 2 | 通过 | 修改特效位置，另存 BMD |
| 16 | `ae_check_model_dependencies` | 1 | 通过 | 查询游戏 WSModel 的依赖报告 |
| 17 | `ae_close_tab` | 75 | 通过 | 检查归属并关闭本会话标签，覆盖 Kitbash 完全撤销和 VFX 逐字节恢复 |
| 18 | `ae_copy_asset` | 1 | 通过 | 在测试包内复制文本资源 |
| 19 | `ae_create_pack` | 12 | 通过 | 新建空白测试包，校验可编辑目标 |
| 20 | `ae_csc_edit` | 2 | 通过 | 修改焦点坐标并另存场景 |
| 21 | `ae_csc_inspect` | 1 | 通过 | 读取战役复合场景 |
| 22 | `ae_data_edit` | 4 | 通过 | 改写 CSC 结束时间和 TWUI 注释，回读新文件 |
| 23 | `ae_data_inspect` | 5 | 通过 | 按 JSON 指针读取原件和副本 |
| 24 | `ae_editor_bind` | 23 | 通过 | 在关键帧、重定向、坐骑、骨架和粒子编辑器读槽和载入资源，清除 VFX 参照模型 |
| 25 | `ae_editor_capabilities` | 24 | 通过 | 读取 SuperView 的启动能力 |
| 26 | `ae_editor_control` | 136 | 通过 | 实际设置贴图通道、可见性、关键帧选项和音频检索，选择骨骼、事件、战役状态及函数，调用变换和历史命令 |
| 27 | `ae_editor_controls` | 92 | 通过 | 22 个注册编辑器均读取根对象。另取骨骼、META、战役状态、动画包和场景节点等子对象 |
| 28 | `ae_editor_snapshot` | 66 | 通过 | 另存 BMD、CSC、VFX、XML、关键帧动作、骨架、META、战役 BIN、动画包、VMD 和两种只读诊断文本。96 根骨骼的逆矩阵最大绝对误差为 0 |
| 29 | `ae_editor_state` | 74 | 通过 | 核对标签归属、关闭条件和撤销状态 |
| 30 | `ae_exchange_prepare` | 21 | 通过 | 预检、创建会话专用交换目录并核对隔离状态 |
| 31 | `ae_export_asset` | 2 | 通过 | 导出 WEM 和原始片段到交换目录 |
| 32 | `ae_get_capabilities` | 22 | 通过 | 每个会话核对 AE 清单与服务工具名完全一致 |
| 33 | `ae_git_action` | 34 | 通过 | 在临时工作库和本地裸库运行全部 15 种操作，核对分支提交一致 |
| 34 | `ae_git_status` | 1 | 通过 | 读取 GitManager 当前面板状态 |
| 35 | `ae_gltf_export` | 2 | 通过 | 从游戏 WSModel 导出静态 GLB |
| 36 | `ae_gltf_export_rigged` | 2 | 通过 | 导出含骨骼、动作、材质和贴图的 15021672 字节 GLB |
| 37 | `ae_gltf_import` | 2 | 通过 | 将静态 GLB 回导为新 RMV2 |
| 38 | `ae_gltf_import_rigged` | 2 | 通过 | 预检无警告，回导 6 项输出并打包校验 |
| 39 | `ae_gltf_inspect` | 1 | 通过 | 检查蒙皮、贴图、动作、材质均存在 |
| 40 | `ae_import_asset` | 6 | 通过 | 将 META、BNK、WAV、PNG 等样本导入测试包 |
| 41 | `ae_import_into_tab` | 1 | 通过 | 向 Kitbash 导入头部模型作为参考对象 |
| 42 | `ae_inspect_asset` | 3 | 通过 | 从 WSModel 解析几何资源路径 |
| 43 | `ae_kitbash_animation` | 6 | 通过 | 载入并播放动作，定位第 12 帧，预览后停止 |
| 44 | `ae_kitbash_arrange` | 24 | 通过 | 排序、指定次序、改名、显隐、枢轴、简化、拆分、静态副本、删除低层 LOD，逐项撤销 |
| 45 | `ae_kitbash_copy` | 2 | 通过 | 从参考模型复制网格并再次复制 |
| 46 | `ae_kitbash_edit_faces` | 2 | 通过 | 分离面 0 并撤销，核对几何摘要恢复 |
| 47 | `ae_kitbash_edit_vertices` | 2 | 通过 | 移动顶点 0 并撤销，核对几何摘要恢复 |
| 48 | `ae_kitbash_generate_lods` | 1 | 通过 | 新增三级远景，另存时共有四级 |
| 49 | `ae_kitbash_geometry` | 5 | 通过 | 读取几何摘要并核对顶点骨骼索引 |
| 50 | `ae_kitbash_material` | 2 | 通过 | 回读着色器修改后的透明开关 |
| 51 | `ae_kitbash_merge` | 1 | 通过 | 合并两份同源无挂点网格，校验顶点数翻倍并撤销 |
| 52 | `ae_kitbash_objects` | 1 | 通过 | 对网格进行分组并撤销 |
| 53 | `ae_kitbash_pin` | 2 | 通过 | 使用另一网格的顶点 0 进行吸附预检和确认 |
| 54 | `ae_kitbash_preview` | 1 | 通过 | 获取暂停姿势的 512 像素 PNG，人工复核 |
| 55 | `ae_kitbash_redo` | 2 | 通过 | 重做变换并再次撤销 |
| 56 | `ae_kitbash_save_model` | 2 | 通过 | 将四级模型另存为 WSModel，每级网格数为 4、4、3、3 |
| 57 | `ae_kitbash_scene` | 13 | 通过 | 查询主模型、参考网格和可见性，撤销后核对节点 |
| 58 | `ae_kitbash_select` | 2 | 通过 | 选中主网格 |
| 59 | `ae_kitbash_selection` | 17 | 通过 | 面 0 扩展至 18 个面，核对边、顶点、反选、全选与清空 |
| 60 | `ae_kitbash_set_material` | 1 | 通过 | 切换透明开关，随后跨 LOD 同步 |
| 61 | `ae_kitbash_set_weights` | 2 | 通过 | 修改单顶点权重并核对撤销后摘要 |
| 62 | `ae_kitbash_shader` | 3 | 通过 | 读取 20 个控件，切换 UseAlpha，回读并撤销 |
| 63 | `ae_kitbash_skin` | 5 | 通过 | 读取蒙皮并核对撤销前后摘要 |
| 64 | `ae_kitbash_skin_wrap` | 2 | 通过 | 执行邻近三角形蒙皮预检和确认 |
| 65 | `ae_kitbash_surface` | 2 | 通过 | 改 UV 并重算法线与切线，核对撤销 |
| 66 | `ae_kitbash_sync_material` | 2 | 通过 | 将透明开关同步到三个 LOD，核对结果数 |
| 67 | `ae_kitbash_transform` | 1 | 通过 | 平移模型并完成撤销、重做 |
| 68 | `ae_kitbash_undo` | 30 | 通过 | 撤销几何、材质、蒙皮和对象编辑 |
| 69 | `ae_kitbash_weight_rows` | 2 | 通过 | 两个顶点分别写入不同权重并读取第二个顶点验证 |
| 70 | `ae_list_editors` | 3 | 通过 | 列举 22 个已注册编辑器并复查打开入口 |
| 71 | `ae_list_packs` | 35 | 通过 | 获取游戏包和测试包，检查待保存状态 |
| 72 | `ae_list_plugins` | 3 | 通过 | 查询已加载插件，含配套插件 |
| 73 | `ae_list_tabs` | 2 | 通过 | 读取测试前标签列表 |
| 74 | `ae_load_pack` | 1 | 通过 | 加载另存副本，核对只读状态和 23 个文件 |
| 75 | `ae_meta_edit` | 2 | 通过 | 增加 IMPACT_POS 事件后回读条目数 |
| 76 | `ae_meta_inspect` | 2 | 通过 | 对比原件和另存 META 的事件列表 |
| 77 | `ae_model_rerig` | 2 | 通过 | 显式重映射骨骼并另存 RMV2 |
| 78 | `ae_open_asset` | 47 | 通过 | 以 Kitbash、特效和预制件编辑器打开指定资源 |
| 79 | `ae_open_editor` | 28 | 通过 | 新建空白 Kitbash、特效和 SuperView 标签 |
| 80 | `ae_pack_action` | 20 | 通过 | 测试普通包的 10 种操作，核对改名、移动、排除、包含、备份后移除、重载和卸载 |
| 81 | `ae_pack_report` | 1 | 通过 | 查询测试包统计及分页内容 |
| 82 | `ae_plugin_configure` | 20 | 通过 | 在隔离配置切换启用状态，修改及回读两个插件的偏好 |
| 83 | `ae_plugin_market` | 32 | 通过 | 查询官方目录，隔离安装、更新、移除示例插件及本地 ZIP，验证取消和应用 |
| 84 | `ae_project_copy` | 2 | 通过 | 按预检清单批量复制文件 |
| 85 | `ae_project_verify` | 1 | 通过 | 核对复制回执已完整 |
| 86 | `ae_read_bytes` | 1 | 通过 | 读取测试文本前 8 字节 |
| 87 | `ae_read_text` | 2 | 通过 | 读取中文测试文本并核对替换结果 |
| 88 | `ae_replace_text` | 1 | 通过 | 按源摘要将 ABC 替换成 DEF |
| 89 | `ae_resolve_asset` | 1 | 通过 | 解析 WSModel 并确认来源为游戏包 |
| 90 | `ae_save_pack` | 12 | 通过 | 保存测试包和另存副本，核对待保存状态 |
| 91 | `ae_scene_element` | 50 | 通过 | 新增 BMD 和 CSC 节点，按类型另存回读并撤销 |
| 92 | `ae_scene_playback` | 6 | 通过 | 操作 VFX 播放及定位，暂停 SuperView 编排时钟 |
| 93 | `ae_scene_preview` | 1 | 通过 | 在三维标签生成并检查模型 PNG |
| 94 | `ae_search_assets` | 5 | 通过 | 搜索游戏动作包并选取大小样本 |
| 95 | `ae_select_tab` | 1 | 通过 | 选中测试 Kitbash 标签 |
| 96 | `ae_skeleton_edit` | 2 | 通过 | 修改根骨骼位移，另存配对文件 |
| 97 | `ae_skeleton_inspect` | 4 | 通过 | 查询原骨架与重建副本 |
| 98 | `ae_skeleton_rebuild` | 2 | 通过 | 重建为三根骨骼，回读确认数量 |
| 99 | `ae_soundbank_event` | 2 | 通过 | 测试库事件写入动作 123，追踪验证 |
| 100 | `ae_soundbank_extract` | 2 | 通过 | 提取 WEM 并对比源文件摘要 |
| 101 | `ae_soundbank_extract_raw` | 2 | 通过 | 提取非 RIFF 原始片段并逐字节比对 |
| 102 | `ae_soundbank_inspect` | 3 | 通过 | 读取样本库和游戏库的 HIRC 目录 |
| 103 | `ae_soundbank_object` | 18 | 通过 | 修改动作 ID 与两种真实容器字段，逆向修改后整库摘要一致 |
| 104 | `ae_soundbank_trace` | 3 | 通过 | 追踪事件、随机序列容器和混音器引用 |
| 105 | `ae_status` | 33 | 通过 | 核对 AE 进程、插件版本、打开标签和未保存状态 |
| 106 | `ae_superview_tracks` | 18 | 通过 | 主轨载入，副轨新增、重排、变速、定位、播放、暂停和移除 |
| 107 | `ae_texture_compress` | 4 | 通过 | 压缩基础颜色和法线两种 DDS，分别回读 10 级 mip |
| 108 | `ae_texture_convert` | 2 | 通过 | 将 PNG 转为 DDS 并写入测试包 |
| 109 | `ae_texture_preview` | 2 | 通过 | 解码预览两种压缩纹理并核验 mip 数 |
| 110 | `ae_vfx_edit` | 2 | 通过 | 修改风力系数并保存到 vfx 目录下的新 XML |
| 111 | `ae_vfx_inspect` | 1 | 通过 | 查询火焰特效的生效参数 |
| 112 | `ae_viewport_camera` | 20 | 通过 | 查询 9 个视口，Kitbash 执行聚焦、全景、复位及正交和透视切换 |
| 113 | `ae_viewport_capture` | 10 | 通过 | 核看 10 张 AE 原生视口 PNG，覆盖粒子、预制体、地形与双轨场景 |
| 114 | `ae_viewport_render` | 27 | 通过 | 9 个视口逐一修改灯光、剔除、网格和阵营色，回读后还原 |
| 115 | `ae_vmd_composition` | 1 | 通过 | 查询测试 VMD 当前组合 |
| 116 | `ae_vmd_edit` | 2 | 通过 | 将节点概率修改为 0.75，另存副本 |
| 117 | `ae_vmd_issues` | 1 | 通过 | 检查测试组合的引用问题 |
| 118 | `ae_vmd_preview` | 1 | 通过 | 对测试组合生成并核看 320 像素模型 PNG |
| 119 | `ae_vmd_save_composition` | 2 | 通过 | 将所选组合另存为新 VMD |
| 120 | `ae_vmd_tree` | 1 | 通过 | 解析测试组合并确认 3 个节点 |
| 121 | `ae_workflow_build` | 4 | 通过 | 先验证 2 个文件，再独立构建并验证 8 个文件 |
| 122 | `ae_workflow_inspect` | 3 | 通过 | 核对工程清单及保存前后摘要 |
| 123 | `ae_workflow_run` | 2 | 通过 | 批量完成 CSC 时长调整和 BMD 移动 |
| 124 | `ae_write_text` | 3 | 通过 | 写入带中文的测试文本和测试 VMD |
