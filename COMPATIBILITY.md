# AssetEditorMCP 兼容性与覆盖范围

## 2.6.0 · AssetEditor 0.81.0

宿主为 [AssetEditor v0.81](https://github.com/donkeyProgramming/TheAssetEditor/releases/tag/v0.81)，对应提交 [55ccbcb](https://github.com/donkeyProgramming/TheAssetEditor/commit/55ccbcb58f4a58337b276973e9e2cffe086cc429)。插件 ID 仍为 `asset-editor-mcp`。新版客户端应发现 129 个工具。升级后需重新连接客户端以刷新参数。访问权限由宿主和各客户端授权共同决定。

| 范围 | 当前支持与验证入口 |
| --- | --- |
| 安装与升级 | [2.6.0 下载](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.6.0) · [中英文安装说明](README.md) · [发布流程](.github/workflows/build.yml) |
| MCP | Python、TypeScript 和 Codex 本地 stdio，见[实测范围](MCP-2.6-validation.md)和[129 项调用记录](MCP-2.6-test.3-tools.csv)及[多会话指南](MCP-2.6.md) |
| 文件夹工程与原生命令 | [打开已有工程](MCP-2.5.md) · [21 项控件](MCP-2.5-controls.csv) · [带参命令与文件树](MCP-2.5-parameters.csv) · [源码对照](MCP-2.5-commands.csv) |
| 资产与编辑器 | [工程与资产](MCP-2.1.md) · [场景、音频与插件](MCP-2.2.md) · [编辑器控制](MCP-2.3.md) · [命令映射](MCP-2.3-commands.csv) |
| Git | [本地 41 项](MCP-2.6-test.3-git.csv)依赖 Git Manager 和 Git for Windows。已验证 0.3.5、0.6.0 和 0.6.1，按接口判断兼容性。Git Manager 的远端管理尚未接入 |
| 测试边界 | 核验了本地调用、工程结果和 Git 面板视图模型。未逐项验收所有客户端界面、全部资产组合或游戏内表现 |

## 2.0.1 历史兼容性记录

以下各节保留上一正式版的测试条件和结果。适用版本 `2.0.1`。基线为 [AssetEditor v0.80](https://github.com/donkeyProgramming/TheAssetEditor/releases/tag/v0.80) 的 [c4e82b8](https://github.com/donkeyProgramming/TheAssetEditor/commit/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd)。工具是否可用还取决于宿主实际注册的接口、当前工程和客户端授权。

## 客户端和协议

插件运行在本机 AE 进程中。客户端通过 [MCP 标准输入输出](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports) 启动独立服务，服务通过同一 Windows 账户的命名管道请求 AE。使用时不需要其他智能体的账户、程序或配置。尚未提供远程 HTTP 服务。仅能连接云端 URL 的产品无法直接连接。

| 客户端或接口 | 入口 | 本轮证据 |
| --- | --- | --- |
| [Python MCP SDK](https://github.com/modelcontextprotocol/python-sdk) 2.3.0 | JSON | 实际握手，工具发现、错误返回、中文读写和 PNG 哈希验证通过 |
| [TypeScript MCP SDK](https://github.com/modelcontextprotocol/typescript-sdk) 1.32.2 | 读取 VS Code 格式的启动参数 | 完成同组调用并验证图片。两款 SDK 使用不同密钥和服务进程连接同一个临时 AE 宿主，核验授权名称和跨会话关闭保护 |
| Codex CLI | TOML | 在隔离的 `CODEX_HOME` 中用设置页生成的配置注册 stdio，通过临时 app-server 会话检查工具发现和只读调用，无模型请求 |
| 独立 stdio 测试客户端 | 直接启动服务 | 覆盖 JSON-RPC、工具返回、权限与错误、模型编辑、打包和重新加载。4 个独立进程并发核对身份、只读限制和同一摘要的竞争写入 |
| [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers)、[Claude Code](https://code.claude.com/docs/en/mcp)、[Gemini CLI](https://geminicli.com/docs/tools/mcp-server/) | 在对应配置文件合并 `mcpServers.asseteditor` | 已提供标准 JSON 条目。尚未逐款运行 |
| [VS Code](https://code.visualstudio.com/docs/agent-customization/mcp-servers) | `mcp.json` 的 `servers.asseteditor` | 已验证生成内容和命令路径。尚未在产品界面验收 |
| Cursor、Cline 和其他本地客户端 | 按当前产品配置选择命令或 JSON 条目 | 需支持本机 stdio。工具审批、图片显示、超时和工具数量限制需逐款确认 |

`--config` 仅打印配置。服务在无参数模式下只向标准输出写入协议消息。工具同时返回结构化数据和 JSON 文本，图片另有 PNG 内容块。只读取文本的客户端仍能得到元数据。程序不安装客户端，也不自动改写配置。配置步骤见[接入说明](README.md#在-ae-中连接智能体)。

使用独立 stdio 测试进程分别请求 `2024-11-05`、`2025-03-26`、`2025-06-18` 和 `2025-11-25`，服务均按请求版本握手。4 组均发现 80 个工具，核对字符串请求 ID、纯文本读取、中文写入、写冲突和 PNG 内容。覆盖范围仅限这些用例，客户端界面和其他协议特性仍需单独验证。

## 跨编辑器协作

同一套 [MCP 工作流](README.md#跨编辑器制作一个-mod) 可通过不同本地客户端运行。`ae_workflow_run` 支持跨编辑器批量预检、执行和恢复。`ae_workflow_inspect` 可只读清点小型工程，`ae_workflow_build` 要求写入和交换目录权限，使用完整清单新建本地 Pack。独立客户端可以交接工程中已保存的副本。工作流不会执行脚本、替其他客户端关闭标签或发布 Mod。

[双客户端联调](Test.AssetEditorMCP/MarketplaceTests.cs) 使用两个独立密钥连接同一隔离宿主。[Python 客户端](Test.AssetEditorMCP/Clients/probe.py) 生成时长为 3 秒的复合场景和截取过的音频。[TypeScript 客户端](Test.AssetEditorMCP/Clients/probe.mjs) 使用自己的连接读取该场景，生成 5 秒副本并更新预制件副本中的引用。已核对 3 秒场景摘要保持不变。

## 工程复制

支持当前可编辑普通 Pack 及文件夹工程。批量复制沿用已加载包中的内容，只有明确选择的资产和指定范围内的依赖进入目标。相同目标按内容去重，不同路径维持原引用。临时工程已验证写入中断、清单比对和补齐缺失文件。文件夹工程没有自动回滚。详见[恢复步骤](README.md#批量复制和中断恢复)。

## 建模工具互通

已有的 `gltf` 插件需在 AE 中启用。支持[静态 GLB 文件交换](README.md#和-blender-交换静态模型)，包括独立检查、导出、导入和重新打开。内置转换器和 Blender 5.2.2 LTS 使用隔离后台进程测试过几何往返。尚未联调其他智能体的 Blender MCP 插件。暂不支持 JSON 加外部文件的 `.gltf`、材质还原、骨骼权重和动作往返。

## 插件目录与分发

| 核对项 | 当前结论 |
| --- | --- |
| 宿主版本 | 官方 Windows 包 `AssetEditor_080.rar`，EXE 产品版本 `0.80.0+c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd`。根层清单的 `assetEditorVersion` 为 `0.80.0` |
| 插件标识 | `asset-editor-mcp`、`Editors.AssetEditorMCP.dll`。已核对[内置标识表](https://github.com/TheAssetEditorGroup/TheAssetEditor-Plugins/blob/main/built-in.json)和社区目录 |
| ZIP 布局 | 对照[目录校验器](https://github.com/TheAssetEditorGroup/TheAssetEditor-Plugins/blob/main/tools/plugin_list.py)。从 0.9.0 起，根层直接包含清单和入口 DLL。使用独立服务子目录，附本地中英文帮助和第三方声明。旧版带外层目录的 ZIP 仍可供 AE 本地安装测试 |
| 安装与更新 | [安装回归](Test.AssetEditorMCP/MarketplaceTests.cs) 使用真实 `PluginListService`、`PluginInstaller` 和本地模拟下载。在临时目录拒绝损坏下载、验证从旧包升级、卸载、重新安装、加载及客户端调用。尚未访问线上目录执行用户安装 |
| 构建与来源证明 | [仓库工作流](.github/workflows/build.yml) 引用[官方共享构建](https://github.com/TheAssetEditorGroup/TheAssetEditor-Plugins/blob/b86c2cfc313e0678e97a37e512a30cb796136851/.github/workflows/build-plugin.yml)。分支和 PR 用于检查。发布时选择匹配的 `vX.Y.Z` 标签并在手动工作流中启用 `publish` |
| 源码和许可证 | [插件源码](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP) 采用 [MIT](LICENSE)。依赖采用各自许可，见[第三方声明](AssetEditorMCP.Server/THIRD-PARTY-NOTICES.txt) |
| 正式收录 | [目录申请 #7](https://github.com/TheAssetEditorGroup/TheAssetEditor-Plugins/pull/7) 已合并。[2.0.1](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.1) 沿用 [2.0.0](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.0.0) 的插件 ID。市场索引刷新前可从文件安装 |

v0.80 的[选版逻辑](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/AssetEditor.Hosting/Plugins/PluginList.cs)优先选精确匹配宿主的最新版本。缺少匹配时，才会回退到面向较早宿主的版本。[浏览页](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/AssetEditor/ViewModels/PluginBrowserViewModel.cs)仅在候选版本高于可管理的已装版本时提供更新。同 ID 的 2.0.1 与 2.0.0 同时列出时，v0.80 会选 2.0.1。开发目录挂载的版本由启动环境管理，市场无法更新或移除。切换前断开客户端并取消旧挂载。

[离线核验](TECHNICAL.md#从源码构建)支持比较候选 SHA-256、独立清单与包内文件，检查插件和服务依赖清单的版本。本地核验不访问市场，也不生成发布来源证明。

普通安装需用户先在 AE 中授权。服务不主动访问互联网，不收集遥测，不下载或执行更新脚本。MCP 客户端可能按用户的配置将工具结果交给远程模型。默认共享模式兼容原有配置。可在设置页[按客户端分别授权](README.md#为不同智能体分别授权)，使用支持传递进程环境变量的本机客户端。文件夹工程可能即时写入。更新前断开启动服务的客户端，避免其继续使用旧协议或占用文件。

### 本地分发核验

[分发测试](Test.AssetEditorMCP/DistributionTests.cs) 使用临时中文路径和精简进程环境，在无 Codex、Node.js 和 Python 启动路径的情况下直接运行服务，验证独立密钥和只读访问。此项未测试新 Windows 账户或缺少 .NET 的机器。

服务附带 `ModelContextProtocol.Core` 2.4.1、`Microsoft.Extensions.AI.Abstractions` 10.11.0、`Microsoft.Extensions.DependencyInjection.Abstractions` 和 `Microsoft.Extensions.Logging.Abstractions` 10.0.14。版本与[第三方声明](AssetEditorMCP.Server/THIRD-PARTY-NOTICES.txt)核对，另附同版依赖包的 Microsoft 声明。此项只核对交付文件，开源许可及第三方分发条件仍需正式审核。

## AE 编辑器覆盖表

`DiscoveryAndAutoConnection` 将 `ae_list_plugins` 和 `ae_list_editors` 的实际结果记录为 `editor-coverage.json`。本次发现 24 个内置插件、1 个本插件和 22 个编辑器。下表的文件列表示注册规则。打开文件前用 `ae_asset_info.editorIds` 确认，多个候选时显式选择。

[离屏测试](Test.AssetEditorMCP/EditorLifecycleTests.cs) 已通过 MCP 对 22 个编辑器各验证至少一种打开方式。19 个可从工具菜单空白启动，15 个登记文件入口，两者有 12 个重叠。仅文件入口的 `XML_VariantMesh_Editor`、`XML_Anim_Editor`、`XML_InvBoneEditor` 使用真实样本测试。未对 15 个编辑器的所有格式逐项验收。`ae_editor_state` 可读取通用状态。各编辑器内部的专用编辑和导出功能仍需逐项接入。

19 个空白标签中有 13 个通过 `ae_close_tab` 关闭，另外 6 个未实现 `ISaveableEditor`，工具拒绝关闭。分别是动画批量导出器、音频浏览器、纹理查看器、骑乘者动画编辑器、动画重定向工具和音乐脚本查看器。详见[关闭保护](TECHNICAL.md#编辑器入口和标签保护)。

| 实际注册 ID | 文件或入口 | 当前范围与缺口 |
| --- | --- | --- |
| `XML_VariantMesh_Editor` | .variantmeshdefinition | 已实现包内 VMD 树、选择、预览、诊断、编辑副本与另存。未控制该标签文本缓冲区 |
| `XML_Editor` | XML、JSON、文本文档、CSV、WSModel、材质等 | 已测试文本标签、UTF-8 读写及打开文件保护。没有通用未保存缓冲区编辑 |
| `AnimationPack_Editor` | .animpack | 已支持包内条目查询、提取、替换及移除并另存。未解析各游戏内部事件和条目语义 |
| `XML_Anim_Editor` | .anim | 可读局部通道、采样组合姿势、裁剪单段或多段动画副本。未修改标签时间轴 |
| `XML_InvBoneEditor` | .bone_inv_trans_mats | 可与同包绑定骨架比对，骨架另存时生成配对矩阵。无任意矩阵修改 |
| `AnimationBatchExporter_Editor` | 工具菜单 | 可启动，未接入批量导出 |
| `Audio_Editor` | 工具菜单 | 使用共享编解码器[检查和转换短音频](README.md#检查和转换音频)，支持裁剪和调整增益。未控制播放或改写事件工程 |
| `AudioExplorer_Editor` | 工具菜单 | 按文件和编号查询 BNK 的对象与媒体，可提取完整短 WEM。未实现跨库事件追踪 |
| `Kitbash_Editor` | RMV2、VMD、WSModel | 已验证场景树、导入参考、选择、复制、变换、合并、材质、LOD、预览和另存。支持顶点与主 UV 平移、面复制、拆分与移除，同一服务会话内按序撤销及重做。模型和 VMD 组合可生成四视角图、查询取景和同机位像素差异。支持双权重或四权重网格的影响检查及指定顶点权重重设。未提供法线重建或任意原生命令重做 |
| `Meta_Editor` | .anm.meta、.meta、.snd.meta | 未提供事件轨道和元数据编辑接口 |
| `SuperView_Editor` | 工具菜单 | 可启动并查询多文件状态，未接入场景编排 |
| `Texture_Editor` | .dds、.png、.jpeg | 无需标签即可预览包中 PNG、部分 2D DDS 和单独通道，在可编辑包新建转换副本。已测 DXT1、DXGI 72 和 BGRA8。仅输出单级 PNG 或未压缩 BGRA8 DDS，未覆盖 JPEG、BC 压缩输出或游戏专用法线转换 |
| `MountTool_Editor` | 工具菜单 | 调用内置转换器进行同步与挂接模式转换。未自动修改槽位或调整骑手网格 |
| `AnimationKeyFrame_Editor` | 工具菜单 | 可启动，未接入关键帧读写 |
| `VisualSkeletonEditor` | .anim，限定目录 | 从包读取层级及绑定位置，可偏移骨骼并另存 v7/v8 骨架和逆矩阵。未提供增删或重排骨骼 |
| `AnimationRetarget_Editor` | 工具菜单 | 使用内置重定向服务生成动作副本，按同名匹配或指定映射。未操作该工具的未保存界面状态 |
| `BMD_Editor` | .bmd、.bin，限定文件名 | [查询七类对象](README.md#调整场景和预制件)，可移动声音以外六类对象并另存。未开放地形和布阵编辑 |
| `Csc_Editor` | .csc | 查询元素和时间范围，可另存时长与焦点，不编辑关键帧或渲染场景 |
| `Vfx_Editor` | vfx 目录内 XML | 支持发射器及渲染栈分画质数值查询与编辑副本。未提供粒子播放、曲线或行为链修改 |
| `XML_CampaginBin_Edtior` | 战役动画数据库 .bin | 保留宿主原始 ID。缺少数据库条目操作 |
| `MusicDat_Editor` | 指定音乐 .dat | 缺少音乐脚本专用操作 |
| `MusicProject_Editor` | .mproj | 缺少音乐工程专用操作 |

补充核对了不注册编辑器的内置插件。`audio` 和 `game-file-reports` 提供报告菜单，`texture-import-export` 与 `gltf` 注册格式转换服务，`ipc` 处理外部打开请求。[TWUI](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/Editors/TwuiEditor/Editor.Twui/TwuiPlugin.cs) 的图形编辑器仅在附加调试器时注册。当前提供菜单信息发现，不执行任意菜单、命令或脚本。只有 Kitbash 注册的视图模型实现 `IAcceptsImportedFile`，导入具体文件仍要通过宿主的 `CanImport` 检查。

## 验证边界

离线测试覆盖固定宿主、安装器和 MCP 协议。不同客户端的工具审批、图片呈现和超时行为可能有差异。宿主更新后应复核接口和安装流程。文件回读、波形分析和离屏截图无法验证游戏内的模型、动画、场景、特效、音频事件或 Pack 加载顺序。
