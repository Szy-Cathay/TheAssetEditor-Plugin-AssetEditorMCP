# 技术手册

正式版 2.6.0 的第 129 个工具是 [`ae_session`](MCP-2.6.md)。连接分配见 [Instances.cs](AssetEditorMCP.Server/Instances.cs) 和 [Bridge.cs](AssetEditorMCP.Server/Bridge.cs)。工具刷新见 [ToolCatalog.cs](AssetEditorMCP.Server/ToolCatalog.cs)。会话的编辑保护见 [SessionCoordination.cs](Editors.AssetEditorMCP/SessionCoordination.cs)。

正式版 2.6.0 适配 AE 0.81.0，提供 129 个 MCP 工具。[工程和原生命令调用](MCP-2.5.md) · [验证范围](MCP-2.6-validation.md)。下文按对应的已发布版本查阅。

相关版本参阅[2.4 本地 Git](MCP-2.4.md)、[逐项实测](MCP-2.4-validation.md)、[2.3 工具指南](MCP-2.3.md)、[2.2 工具](MCP-2.2.md)及[2.1 大工程工具](MCP-2.1.md)。

[正式包](https://github.com/Szy-Cathay/TheAssetEditor-Plugin-AssetEditorMCP/releases/tag/v2.6.0)下载后置于 `packages\release\2.6.0`。以下命令在仓库根目录运行。测试源码前先完成下方构建。

## 本地 Git 接口复验

`ae_git_action` 的 41 个本地动作和错误处理见[操作清单](MCP-2.4.md)。无 Git Manager 的默认回归包含 `LocalGitRequiresGitManager`。2.6.0 检查已加载的插件 ID、程序集名和所需的接口。版本号仅用于显示。分别在独立测试目录放一份 `git-manager` 插件副本（0.3.5、0.6.0 或 0.6.1），令 `AE_MCP_PEER_PLUGINS` 指向它的父目录，再运行下面的专项。测试创建临时仓库，校验面板和嵌套工程的作用范围、过期确认及提交草稿。`NativeGitUnknownVersion` 在隔离宿主内临时改变插件报告的版本号，复验独立仓库初始化与工程操作。两项测试分别执行。

```powershell
$env:AE_MCP_PEER_PLUGINS = (Resolve-Path .\.local\v260\peer).Path
$env:AE_MCP_TEST_ARCHIVE = (Resolve-Path .\packages\release\2.6.0\asset-editor-mcp-2.6.0.zip).Path
dotnet test Test.AssetEditorMCP -c Release --filter FullyQualifiedName~NativeGitProjectScopeAndDraft
dotnet test Test.AssetEditorMCP -c Release --filter FullyQualifiedName~NativeGitUnknownVersion
Remove-Item Env:AE_MCP_PEER_PLUGINS, Env:AE_MCP_TEST_ARCHIVE
```

## 从源码构建

Windows x64，PowerShell 7，支持 `net10.0-windows` 的 SDK 和 .NET 10 Desktop Runtime。本次使用 SDK 11.0.100 和 Desktop Runtime 10.0.15。Kitbash 离屏测试需要支持 MonoGame HiDef 的图形设备。

从项目根目录运行以下命令。Git 子模块固定在 [AssetEditor 0.81.0 的 55ccbcb](https://github.com/donkeyProgramming/TheAssetEditor/commit/55ccbcb58f4a58337b276973e9e2cffe086cc429)。首次在干净环境构建时按宿主清单还原 MonoGame 工具。

默认输出到 `DevPlugins\asset-editor-mcp`。要保留已有开发版，在构建前设置 `$env:AE_MCP_DEV_PLUGINS = Join-Path $PWD '.local\v210\DevPlugins'`，在同一 PowerShell 会话里构建、测试和打包。这个变量指定开发插件的父目录绝对路径。启动器也读取它，显式传入的 `-PluginFolder` 优先。更改开发目录或 EXE 路径都不会隔离 AE 的个人配置。仅生成客户端配置时可用 `-CheckOnly`，它不启动 AE，也不读取待安装队列。

```powershell
git submodule update --init --recursive
Push-Location .\TheAssetEditor\GameWorld\ContentProject
try { dotnet tool restore } finally { Pop-Location }
dotnet restore .\TheAssetEditor\AssetEditor\AssetEditor.csproj
dotnet build .\AssetEditorMCP.slnx --configuration Release
dotnet test .\Test.AssetEditorMCP --configuration Release --no-build --no-restore
pwsh -File .\scripts\Start-AssetEditorMCP.ps1 -CheckOnly
```

生成本地测试包使用 `pwsh -File .\scripts\Pack-Test.ps1 -Build 1`。选择未使用的正整数编号。脚本拒绝覆盖已有 ZIP，按文件清单压缩，逐项比较解压文件哈希，再通过 AE 原生安装器在隔离目录安装并测试。通过后复制到 `packages\test` 并核对 ZIP 哈希。可选 `-WithCodex` 需要本地 `codex.exe`，使用独立的 `CODEX_HOME` 和临时会话，无模型请求。常规测试直接通过 stdio 调用 MCP。测试文件、日志和打包暂存位于 `.local`。

加上 `-CheckOnly` 可重建、暂存、安装和测试，跳过复制到 `packages\test`。已有候选保留原样。打包和[离线核验脚本](scripts/Test-PluginArchive.ps1)共用[文件清单](scripts/PluginFiles.psd1)。核验脚本单独运行时只读 ZIP，检查路径、重复项、链接标记、文件大小、插件和服务依赖清单版本、服务运行时与所需 DLL。当前包内每项不得超过 32 MiB。另可传入可信的 `-ExpectedSha256` 和独立清单 `-Manifest` 比较字节摘要。打包时从宿主项目读取版本并与根层清单核对。核对官方 EXE 时取 `VersionInfo.ProductVersion` 中加号前的三段版本作为 `-ExpectedAssetEditorVersion`。只检查布局无法证明来源或确认可加载。

```powershell
pwsh -File .\scripts\Pack-Test.ps1 -CheckOnly
pwsh -File .\scripts\Test-PluginArchive.ps1 -Archive .\packages\release\2.6.0\asset-editor-mcp-2.6.0.zip -ExpectedVersion 2.6.0 -ExpectedAssetEditorVersion 0.81.0
```

## 客户端与安装回归

- [分发回归](Test.AssetEditorMCP/DistributionTests.cs) 对照实际加载包检查清单、服务和插件程序集版本。逐项核验服务运行时 DLL 和还原的 NuGet 包字节，检查第三方声明中的包名、版本行以及随包的 Microsoft 附加声明。单独启动的服务子进程只继承系统目录，用户配置和临时目录均指向空的中文路径。测试缺少密钥、只读权限及中文读取。测试仍使用本机已安装的 .NET 运行时和同一 Windows 账户。

- [协议版本回归](Test.AssetEditorMCP/ProtocolCompatibilityTests.cs) 使用字符串请求 ID 与 4 个协议版本逐一握手，比较插件清单、服务版本、工具集和输入类型。仅消费文本块即可读写中文及表情符号，冲突写入失败后原文保留。对有结构化结果的响应比较 JSON 内容，对图片另查类型、字节数及哈希。

- [客户端配置](ClientConfiguration.cs) 同时编译进服务和插件。`--config json`、`--config vscode`、`--config codex` 和 AE 设置页按实际安装目录输出启动项。客户端启动命令不带参数。插件不读取或修改客户端的配置文件。客户端适配和当前编辑器覆盖见[兼容性记录](COMPATIBILITY.md)。
- [授权设置](Editors.AssetEditorMCP/McpSettings.cs) 默认关闭访问。握手及工具列表由独立服务提供，读写 AE 数据才需要授权。共享模式的 `ae_status.accessSource` 为 `settings` 或 `environment`。启动 AE 前显式设置 `ASSETEDITOR_MCP_ALLOW_UI` 或 `ASSETEDITOR_MCP_ALLOW_WRITE` 为 `0` 或 `1` 会启用开发启动模式。共享模式下允许读取，未设置的额外权限关闭，交换目录只取 `ASSETEDITOR_MCP_EXCHANGE`。独立模式下开发参数只能收紧界面和写入授权，交换目录改用开发目录，仍须有效密钥。开发模式下设置页权限区禁用。
- [独立授权和调用记录](Editors.AssetEditorMCP/ClientAccess.cs) 可按客户端分配。新建或轮换时生成 32 字节随机值，十六进制编码后放入服务进程的 `ASSETEDITOR_MCP_CLIENT_KEY`。JSON、VS Code 和 TOML 使用各自的环境变量配置。服务通过当前 Windows 账户的本机管道随请求传递密钥。AE 设置只保存 SHA-256 摘要，工具参数与响应不包含密钥。普通本机进程、配置文件和剪贴板仍应受信任，授权识别的是密钥持有者。CLI 的 `--config` 永远只输出无密钥模板。
- 独立模式使用 `accessSource=client`。每次在调度线程检查总开关、唯一启用的授权和权限交集。缺失、重复、无效或停用的密钥均被拒绝。客户端名仅做展示。单独的 `allowExchange` 限制读取和写入交换目录，不限制直接写入选中的工程。`ae_save_pack` 保存已有包仅需写入，新输出还要交换目录授权。最近 50 条宿主调用只存内存，记录时间、授权名称、工具、结果类别和用时，不记参数或响应。这里的成功指宿主操作已返回，不保证客户端成功接收。
- [客户端授权回归](Test.AssetEditorMCP/ClientAccessTests.cs) 运行不同密钥的 stdio 服务，覆盖只读、交换目录、即时停用、轮换、重复摘要、设置序列化与重读、开发权限上限。[设置页回归](Test.AssetEditorMCP/ClientPageTests.cs) 在离屏 WPF 页面创建并轮换临时密钥，核对三种配置、下一次打开时的隐藏状态、调用记录与移除后的连接拒绝。未写入个人配置。
- [安装回归](Test.AssetEditorMCP/MarketplaceTests.cs) 通过 `AE_MCP_TEST_ARCHIVE` 指定 ZIP，优先于 `AE_MCP_TEST_FOLDER`。模拟下载只处理本地字节。加载前核对哈希、版本、入口和帮助页。打包脚本默认选择本地测试包中最近的较低版本。验证正式包升级时，给 `Pack-Test.ps1` 加上 `-PreviousArchive .\packages\release\2.0.0\asset-editor-mcp-2.0.0.zip`。测试不会连接线上商店或写入个人插件目录。
- [其他 SDK 联调](scripts/Test-McpClients.ps1) 使用 uv、Python 3.12、Node.js 和 npm，在 `.local` 中安装固定版本的 Python 与 TypeScript MCP SDK。仅测试需要这些工具。两个客户端各自启动独立服务进程，通过同一个测试宿主核对握手、工具描述、错误、UTF-8 读写和 PNG 哈希。以下命令在已构建的源码目录中运行。设置页截图使用单独的 WPF 测试进程。两项测试均无需桌面键鼠。

```powershell
$zip = (Resolve-Path .\packages\release\2.6.0\asset-editor-mcp-2.6.0.zip).Path
pwsh -File .\scripts\Test-McpClients.ps1 -PluginArchive $zip
$oldArchive = $env:AE_MCP_TEST_ARCHIVE
try {
    $env:AE_MCP_TEST_ARCHIVE = $zip
    dotnet test .\Test.AssetEditorMCP -c Release --no-build --no-restore --filter FullyQualifiedName~RenderPluginSettings --logger 'console;verbosity=normal'
} finally { $env:AE_MCP_TEST_ARCHIVE = $oldArchive }
```

## 用本机战锤 3 资源做离屏联调

[InstalledWarhammerLibrary](Test.AssetEditorMCP/HostTests.cs) 需要本机安装《全面战争：战锤 3》，且 AE 已为当前游戏版本建立数据库缓存。该用例默认跳过。按上节构建后，在项目根目录另开 PowerShell 7，单独运行以下命令。

```powershell
$settings = Get-Content -LiteralPath "$HOME\AssetEditor\ApplicationSettings.json" -Raw | ConvertFrom-Json
$env:AE_MCP_WH3_DATA = ($settings.GameDirectories | Where-Object Game -eq 'Warhammer3').Path
$env:AE_MCP_CODEX_EXE = (Get-Command codex.exe -CommandType Application).Source
dotnet test .\Test.AssetEditorMCP -c Release --no-build --no-restore --filter FullyQualifiedName~InstalledWarhammerLibrary --logger 'console;verbosity=normal'
```

`AE_MCP_WH3_DATA` 也可以直接设置为含 `manifest.txt` 的游戏 `data` 目录。默认加载 `DevPlugins\asset-editor-mcp`。验证测试包时，在运行测试前将 `AE_MCP_TEST_FOLDER` 设为解压后含 `plugin.json` 的插件目录绝对路径。未设置 `AE_MCP_CODEX_EXE` 时走 stdio 直连。设置后通过 [Codex CLI 客户端](Test.AssetEditorMCP/CodexProbe.cs) 调用同一组工具，使用隔离配置，无需修改个人 MCP 设置。

用例在测试宿主中加载只读游戏库，查找天廷将军模型，解析几何、材质和动画头，打开离屏 Kitbash 并导入头部参考。测试宿主关闭直接编辑 Pack，在 `.local` 下新建独立文件夹工程，写入中文文本、构建 Pack、只读加载并核对内容与哈希。若缓存失效，先在正常使用的 AE 中更新游戏库。

测试通过 AE 的 `RenderEngineComponent.SaveNextFrame` 在固定机位分别渲染身体和加入头部参考后的模型，关闭网格线、骨架线和叠加文字。日志中 `Kitbash PNGs` 后的目录包含 `kitbash-body_*.png` 和 `kitbash-reference_*.png`。测试检查身体有可见像素，且这组资产添加头部后完全不透明的像素数增加。

然后用 MCP 复制头部参考、变换、合并和撤销。测试客户端会将返回的图片内容保留为 `preview-*.png`，验证 PNG 解码、尺寸和 SHA-256。固定机位下，对比移动前、移动后和撤销后的 RGB 像素，任意通道差值大于 8 计为明显变化。仅对本测试样本要求变换后超过 1,000 像素变化，撤销后少于 500 像素变化。正常使用预览工具无需写入权限，插件不保存图片文件。

[另存回归](Test.AssetEditorMCP/ModelSaveTests.cs) 将两块头部网格复制到 LOD 0 并放大 6%，按身体各级三角面比例添加远景头部。先对近景身体试换头部贴图并切换透明开关，确认可见差异后撤销。再将原身体基础色贴图复制到新路径，修改 LOD 0，单独同步 `BaseColour` 到其他三级。另存模型与 VMD、检查依赖和打包后，卸载临时工程和另一个测试包，再从只读新包打开。比对模型输出文件的 SHA-256，检查各级网格数、三角面数、切换距离、质量、骨架、贴图来源和透明开关。指定 `lod` 分别比较保存前和重新打开后的画面，LOD 0 为 640 × 640，其他级为 512 × 512。每级要求少于 1,000 个像素明显变化。

[变体回归](Test.AssetEditorMCP/VariantTests.cs) 在原版天廷将军 VMD 的副本中只保留一个身体候选，让它指向含头部的新模型，并移除独立头部槽。检查其他槽位、保留的身体元数据及原版哈希。重新加载新包后，测试宿主还调用 AE 的 `VariantMeshCompositionResolver`，确认默认身体候选解析到含四个近景网格的模型。该检查验证资源选择，未模拟游戏随机外观及动作。

组合预览回归分别读取原版、临时选定不同候选的组合和打包后的副本。使用同一机位比较待机动作第 0 帧与第 12 帧、切换候选前后、恢复默认前后。复核标签、场景、相机和文件哈希。独立样本验证空槽、候选回退、嵌套引用、循环、同路径覆盖和挂点解析失败。日志中的 `Default VMD preview`、`Alternate VMD preview`、`Reopened VMD preview` 包含来源、动作帧、实际层级和网格数量。

[嵌套组合回归](Test.AssetEditorMCP/NestedVariantTests.cs) 将同一份 VMD 引用两次，只替换第二处的候选，再折叠第一处分支，校验第二处的标识和选择。另用缺失 DDS 检查从变体到材质的引用链、同名文件精确匹配、路径覆盖及结果上限。原版库测试在临时工程创建两层引用，故意将首选模型指向错误目录，核对回退记录和原版同名模型。再将嵌套选择和直接选择的身体、头部按同一动作帧渲染，校验实际候选编号及画面差异。日志搜索 `Nested VMD issues` 和 `Nested vs. direct candidate selection`。

[另存组合回归](Test.AssetEditorMCP/VariantSaveTests.cs) 将同一嵌套 VMD 的两个引用保存为不同外观，验证保留的元数据、空槽、概率和挂点，覆盖目标冲突、来源变动、缺失依赖和跨包引用。原版库测试在临时文件夹工程中保存试穿组合，核对所有源文件哈希，再改变中间变体内容，打包并卸载临时工程。重新载入新包后，逐一核对三个 VMD 的哈希，通过 AE 原生组合解析器核对身体和头部。以原动作和机位复现试穿结果，要求实际渲染路径一致且明显变化的像素少于 500 个。日志搜索 `Nested save preflight` 和 `Reopened nested outfit`。

[LOD 和依赖回归](Test.AssetEditorMCP/LodAndDependencyTests.cs) 使用 RMV2 V6 样本验证原有多级模型重建、单级模型扩展、撤销与原生重做，检查输出文件头及索引大小。合成的引用关系覆盖缺失文件、无效 XML、重复绑定、被忽略文件、其他 Mod 依赖、同路径覆盖、分页及打包前拦截。

## 核对运行中的 AE

先通过 `ae_status` 核对进程号、游戏、权限、直接编辑设置和未保存状态，再通过 `ae_list_packs` 确认原版库只读、已选工程路径正确。多个 AE 实例并存时，自动连接会列出候选 PID 并拒绝选择。常规测试在此情况下会验证该拒绝行为，并通过指定 PID 的客户端继续测试自己的宿主。

用 `ae_open_asset` 指定 `Kitbash_Editor` 打开身体模型，保存返回的 `tabId`。分别在 `ae_import_into_tab` 前后用同一 `tabId` 调用 `ae_kitbash_scene`，检查参考数量和节点来源。顶点合计包含隐藏的 LOD。新导入的参考节点保持只读，未合并到可编辑模型。

验证文件夹工程打包时只使用空的临时工程和新文件名。用 `ae_load_pack` 只读加载输出，按路径回读并比对内容。若工程设置启用 `EnablePackFileCorruptionDetection`，AE 的[序列化器](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/Shared/SharedCore/Shared.Core/PackFiles/Serialization/PackFileSerializerWriter.cs)会添加三个 `packfile_corruction_detection` 文本文件。核对这三个文件和用户文件的实际内容，不能只按工程文件数判断成功与否。

## 架构

`智能体 → stdio → AssetEditorMCP.Server.exe → Windows 命名管道 → AE 原生插件 → 宿主服务`

- [插件入口](Editors.AssetEditorMCP/Plugin.cs) 继承 `AssetEditorPlugin`，通过 `IStartupTask` 在主线程取得 Dispatcher，依赖注入容器释放时取消监听。宿主的 `Editors/Plugin.props` 生成清单，插件 ID 为 `asset-editor-mcp`。宿主的内置 IPC 只处理 `open`，本插件有独立管道，不替换它。
- [服务入口](AssetEditorMCP.Server/Program.cs) 使用 [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) 的 [ModelContextProtocol.Core 2.4.1](https://www.nuget.org/packages/ModelContextProtocol.Core/2.4.1)。SDK 及其依赖放在 `server` 子目录。连接 AE 前即可完成 MCP 握手和工具发现。工具结果同时包含 JSON 文本和结构化对象。调用失败使用 `isError`。
- [连接](AssetEditorMCP.Server/Bridge.cs) 与 [共享消息格式](Protocol.cs) 使用当前用户专用的命名管道，名称带协议版本、SID 和 PID。单次连接传一对长度前缀 JSON，单帧不超过 2 MiB。每个 stdio 进程依次发起调用，获得发送机会后连接限时 3 秒、通常总限时 60 秒，长任务 16 分钟。若所有连接都被占用，新的请求可能超时。
- [宿主监听器](Editors.AssetEditorMCP/Plugin.cs) 每个 AE 实例同时接收至多 4 条连接。读取请求限时 5 秒，之后排队、执行和回传通常共用 55 秒期限，长任务为 15 分钟。编辑器调用与结果快照由同一信号量保护，授权在进入调度线程后重新解析。这样即使宿主对话框处理嵌套消息也不会交错两个工具的授权。断线取消排队中的任务，已开始的操作可能在超时后完成。`ae_get_capabilities.transport` 提供 `connectionSlots`、`serializedEditorCalls` 和 `maxFrameBytes`。
- [多客户端回归](Test.AssetEditorMCP/TransportTests.cs) 在隔离进程中检查空闲管道、已排队的写入断线取消、4 个不同密钥的 stdio 进程竞争同一摘要、只读隔离和独立中文读写。输出混合负载下 64 次预热后 `ae_status` 往返的中位数、第 95 百分位和最大值，不含服务启动，不代表模型编辑或渲染时间。已构建后单独复测可运行 `dotnet test .\Test.AssetEditorMCP -c Release --no-build --no-restore --filter "FullyQualifiedName~IdleTransportPeer|FullyQualifiedName~DisconnectedQueuedWriter|FullyQualifiedName~FourClientsKeep" --logger 'console;verbosity=normal'`。
- [编辑器服务](Editors.AssetEditorMCP/EditorTools.cs) 按当前游戏筛选容器。Pack、标签和节点使用对象对应的临时 ID。每次调用重新确认对象仍在当前会话。编辑器选择遵守宿主的文件夹条件和最长后缀规则。多个候选时返回选项，避免弹出选择框。其他编辑器自身仍可能显示对话框。
- [读写逻辑](Editors.AssetEditorMCP/PackEdits.cs) 通过 `IPackFileService` 执行，保留 AE 的变更事件、磁盘检查、临时文件和首次备份流程。写入后回读比对。`.pack1` 已存在且本会话还没通过插件保存过这个目标时，插件拒绝覆盖旧备份。手动重载、改写或另存后若磁盘快照失效，需复核并在 AE 重新打开。
- [路径检查](Editors.AssetEditorMCP/Paths.cs) 拒绝绝对资产路径、设备名、父级跳转和备用数据流。文件夹工程保护项目配置、点目录、排除路径和已变化的磁盘文件。交换目录使用平铺文件名，拒绝链接与目录联接。使用专门的本地目录，并在操作期间避免外部程序并发写入。
- [格式解析](Editors.AssetEditorMCP/Inspector.cs) 使用 `Shared.GameFormats`。模型和动画读取头信息，VMD 返回顶层槽位，WSModel 和材质读取引用。Kitbash 场景来自对应编辑器作用域内的 `SceneManager`。`isVisible` 是本地开关，`visibleInScene` 同时检查祖先节点。

## 编辑器入口和标签保护

[权限表](Editors.AssetEditorMCP/Capabilities.cs) 统一供分发和查询使用。`ae_get_capabilities` 的 `permitted` 只判断当前授权，`opensWithFile` 和 `opensWithoutFile` 列出宿主入口，可有交集。`ae_editor_capabilities` 返回 `editor` 注册信息、`tabTools` 接口名、`openTabIds` 以及考虑权限后的入口开关。`tabTools` 还受标签状态和参数约束。`fileTracking` 来自 `IFileEditor`、`IMultiFileEditor` 和 `IHasOpenFiles`，未实现这些接口时无法追踪内部文件。`tracksChanges=false` 时，兼容字段 `modified=false` 不代表没有改动。

[标签管理](Editors.AssetEditorMCP/EditorLifecycle.cs) 通过 `IEditorManager.Create` 启动已加载且注册到工具菜单的内置编辑器。带文件走 `CreateFromFile`。插件仅追踪 `GetAllEditors` 的标签，独立窗口不在范围内。服务每次启动生成临时会话 ID，工具参数不接收该 ID。宿主仅对本次调用新建的对象记录来源和初始文件对象集合。重新选择、复用、重载为新对象、断线重启服务都不会转移关闭权限。会话标记用于防止误关，不能认证客户端产品。独立密钥模式下，同一密钥启动的不同服务进程也不能相互关闭标签。

`ae_editor_state` 返回 `tab`、`ownedBySession`、`canClose`、可能的 `closeBlockReason` 以及 `canRequestImport`。同时传入 `packId` 和 `path` 时，会用 `IAcceptsImportedFile.CanImport` 预检并返回 `canImport`。实际导入仍由 `ae_import_into_tab` 再次检查。关闭时在 AE 调度线程重新检查授权、会话、`ISaveableEditor.HasUnsavedChanges` 和文件集合，再调用 `CloseTool` 并检查标签已移除。无法报告修改状态的标签另看 `canCloseUntracked`。仅限原会话、文件集合不变、有 UI 和写权限且同时传入 `confirm=true`、`allowUntracked=true` 时可关闭。对 Kitbash 已撤销全部本会话编辑但 AE 仍置修改标记的标签，另查 `canCloseReverted`。只在创建时干净、未换文件、没有观察到其他来源写入、原生和 MCP 撤销栈均为空且仍有本会话重做记录时允许 `closeReverted=true`。仍需写权限和显式确认。其他已知未保存修改会拦截关闭。

[入口回归](Test.AssetEditorMCP/EditorLifecycleTests.cs) 在创建模拟游戏容器前初始化离屏渲染资源，避免给测试容器生成用户音频缓存。逐一创建工具菜单标签，另用样本验证三个文件专用入口。复测手动打开、跨服务复用、换文件、文本未保存、过期 ID 和关闭后台标签时的选中状态。测试宿主不会显示真实编辑器窗口。

## 跨编辑器工作流

[工作流执行器](Editors.AssetEditorMCP/Workflow.cs) 使用固定操作清单。现有九种操作外，支持 `ae_soundbank_extract_raw`、`ae_soundbank_event`、`ae_animation_keyframes`、`ae_data_edit`、`ae_meta_edit`、`ae_texture_compress`。`options` 以区分大小写的 camelCase 参数解析，拒绝未知字段、重复字段与缺失的必需参数。客户端不能传入内部的暂存开关、确认单个步骤或透传任意宿主调用。`link_csc` 只引用同批 `ae_csc_edit` 的输出，对预制件反向复原并逐字节核对。

每步在内存中生成输出，强制核对原始资产摘要。预生成内容总量以运行时可用内存的三分之一为限，分批时使用互不冲突的路径。全部生成后才进入[批量写入](Editors.AssetEditorMCP/ProjectCopy.cs)。预检摘要包含操作、源与目标、输出摘要和目标现状。执行按目标路径排序，逐项检查当前可编辑包和路径占用。中断时保留已经写入的内容，依靠原清单、恢复摘要和新计划继续。客户端之间可交接保存后的资产，原标签控制权不会转移。

[工程核验与构建](Editors.AssetEditorMCP/WorkflowBuild.cs) 遍历完整工程。`ae_workflow_inspect` 每页最多 128 项，用返回的 `snapshot` 续页。用 `manifestSha256` 或完整 `receipt` 预检 `ae_workflow_build`。提交会重新核对所有文件和模型摘要，输出新包后重开逐一比较。默认拦截未解析依赖，`allowDependencyIssues=true` 允许复核后带警告打包。它不会修复引用，不能绕过排除项、未保存标签、清单不一致或完整性文件冲突。对已有磁盘路径的普通包，构建会将包头标志和依赖列表纳入预检，使用独立容器写入新路径并在读回时复核。`ae_save_pack` 为现有包指定新 `fileName` 也会另存副本。返回 `detachedCopy=true` 时，原包仍保持待保存状态，是否还需原位保存以 `pendingPackChanges` 为准。

## 音频文件

[音频工具](Editors.AssetEditorMCP/AudioTools.cs) 检查分块范围、RIFF 大小、采样格式、WEM 查找表与包边界后，使用 AE 的 `WemConverter`、`WavFile`、`WemFile` 转换。输入和输出均重新解析。PCM 输出逐字节核对，Vorbis 输出按声道、采样率和解码长度复核。增益的削波检查发生在有损编码前。声压、游戏混音和听感不在数值验证范围内。

`BnkFile.BuildIndex` 按原始生成器版本返回 HIRC 与 DIDX 索引。`ae_soundbank_extract` 验证完整 WEM 后提取，`ae_soundbank_extract_raw` 保留任意 DIDX 原始字节。事件追踪和另存的范围见[新增工具](MCP-2.1.md)。

## 场景文件

[场景工具](Editors.AssetEditorMCP/SceneTools.cs) 每页最多 100 项。BMD 按 AE 的文件命名规则和 FASTBIN0 版本 11 至 27 过滤。使用原生读写器，修改前验证原样往返，修改后重新解析、在内存中复原坐标，再比对整个原文件。七类对象外的条目不在清单内。地形吸附、子场景局部坐标和父级变换仍由游戏处理。

复合场景使用 [ESF 布局检查](Editors.AssetEditorMCP/CscLayout.cs) 限制记录层数、数组长度和字符串表，再由内置 `csc-editor` 读取元素。原生写入器可能重排旧表，故只在原字节副本中改写与宿主解析值一致的固定宽度 ROOT 时长和焦点字段，再用宿主重读。仅支持通过检查的 CAAB 和 CBAB 布局。[场景测试](Test.AssetEditorMCP/SceneTests.cs) 核对预制件旋转和其他对象保留、焦点与时长复原、错误来源及过期计划拒绝。

## 特效文档

[特效工具](Editors.AssetEditorMCP/VfxTools.cs) 使用已加载的 `vfx-editor` 插件的 `VfxDocument` 和 `TierEdits`。支持 UTF-8、有 BOM 的 UTF-8 和带小端 BOM 的 UTF-16。分别处理发射器、渲染栈，返回 0 至 2 档继承后的有效字段，每页最多 100 项。只编辑既有 `value`、`min`、`max` 的有限单精度数值，不接受 XML 片段。预检验证原样保存无字节变化，写入前重新解析并逐档核对，防止范围倒置和误改其他画质。游戏专用参数的取值范围仍需核对。[测试](Test.AssetEditorMCP/VfxTests.cs) 包括画质继承和联动。

## 动作重定向和骑乘

[动作转换](Editors.AssetEditorMCP/MotionTransfer.cs) 从当前宿主已加载的 `animation-retarget` 和 `rider-animation-editor` 获取固定的公共服务类型。只在使用对应功能时需要该插件。重定向调用 `AnimationRemapperService.ReMapAnimation`，要求根骨对根骨，至少两组且来源唯一。骑乘调用 `RiderAttachmentConverter`，需要坐骑与技术骨架共享挂接父骨。`inputRootAtOrigin` 仅描述输入根骨状态，方向由调用者指定。

输入要求 v7/v8、至少两帧、时长为正。展开帧前检查骨骼数与可分配数组长度。生成后按源版本、帧率和时长编码，回读核对帧数和骨架名。外部槽位、事件和模型不随动作另存。见[合成与战锤 3 用例](Test.AssetEditorMCP/MotionTests.cs)。

## 骨架与蒙皮

[骨架工具](Editors.AssetEditorMCP/SkeletonTools.cs) 使用 AE 的 `GameSkeleton` 与 `AnimInvMatrixFile`。支持一段、相同完整帧、唯一骨名、父骨在前和通道按序的绑定骨架。逆矩阵按文件存储的 12 个分量比较，最大绝对差超过 0.001 的矩阵单列计数。v7/v8 骨架平移在新文件重新解码后再生成逆矩阵。新文件名只用英文字母、数字、下划线和短横线。写入会跳过匹配项，冲突在预检时拒绝，发生中断返回核验清单，无自动回滚。

[蒙皮工具](Editors.AssetEditorMCP/KitbashSkin.cs) 检查主模型已有匹配骨架的双权重或四权重网格。权重总和偏差超过 0.005 或有效影响越界时记录异常顶点。修改要求当前可编辑、独立几何、一个或多个不同顶点，骨骼编号不能重复。正权重按比例分配 255 个单位，余数从大到小补齐；舍入后为 0 的输入会被拒绝。沿用顶点缓冲区摘要、计划确认和原生撤销历史。[回归](Test.AssetEditorMCP/RigTests.cs) 覆盖绑定骨架、成对输出、预检冲突、权重写回和 RMV2 解码。

## 动画文件与动画包

[布局检查](Editors.AssetEditorMCP/AnimationLayout.cs) 在调用 AE 原生 `AnimationFile.Create` 前核对 v4 至 v8 动画范围，最多 256 根骨骼、64 个片段，帧与骨骼组合数受数组长度限制。检查层级循环、通道映射与有限值。v8 采用原始打包参数。静态姿势按一帧采样。局部通道不填充绑定姿势。采样返回每页最多 128 根骨骼。

[裁剪副本](Editors.AssetEditorMCP/AnimationTools.cs) 沿用 AE 拼接各段的顺序。裁剪包含两端，逐段复制压缩帧和静态通道，更新段数、帧数及按帧率换算的时长。拒绝静态单姿势片段或任何只留下一个动态帧的片段。不会重置根骨偏移。用 AE 重新解析后才允许写入。未修改外部事件，未验证游戏内播放。

[动画包](Editors.AssetEditorMCP/AnimationPacks.cs) 按 AE `AnimationEntryMetaData` 格式按实际文件长度检查条目数，名称最长 1,024 字节。按原始索引定位，提取时只接受 `.anim`、`.bin`、`.frg`、`.meta`、`.xml`、`.txt` 和 `.dat`。替换或移除时保留其余条目字节和顺序，不会生成空包。源摘要约束索引，计划摘要约束目标、操作和内容。详见[用例](Test.AssetEditorMCP/AnimationTests.cs)。

## 工具清单

本节列出原有 80 项，另有 [2.1.0 新增 27 项](MCP-2.1.md)、[2.2.0 新增 6 项](MCP-2.2.md)和 [2.3.0 新增 11 项](MCP-2.3.md)。工具名、权限以及是否需要交换目录以 `ae_get_capabilities` 为准。

[工具定义与参数](AssetEditorMCP.Server/Tools.cs) 是客户端发现接口的来源。普通安装使用 AE 的插件设置。开发启动时的额外限制见上文。客户端无法通过工具参数打开权限。

| 工具 | 用途 | 权限 |
| --- | --- | --- |
| `ae_status` | 进程、版本、游戏、权限和待保存状态 | 读取 |
| `ae_get_capabilities` | 每个工具的授权要求和当前授权结果、按入口分组的编辑器 ID | 读取 |
| `ae_list_plugins` | 插件状态和编辑器注册情况 | 读取 |
| `ae_list_packs` | 当前游戏的容器、类型、文件数和选中状态 | 读取 |
| `ae_resolve_asset` | 精确路径、同名覆盖关系和 AE 选中的来源 | 读取 |
| `ae_search_assets` | 文件名片段、后缀和分页 | 读取 |
| `ae_asset_info` | 大小、压缩方式、哈希和候选编辑器 | 读取 |
| `ae_inspect_asset` | 模型、动画、变体、WSModel 和材质摘要 | 读取 |
| `ae_workflow_inspect` | 清点工程内容、生成清单并检查模型依赖 | 读取 |
| `ae_workflow_run` | 预检并执行跨编辑器批量任务，支持按清单恢复 | 写入，执行需确认及预检哈希 |
| `ae_workflow_build` | 核对完整清单后构建新 Pack 并重新加载核验 | 写入及交换目录，执行需确认及预检哈希 |
| `ae_audio_inspect` | 检查 WAV 或 WEM，返回解码帧数、峰值与波形包络 | 读取 |
| `ae_audio_convert` | 按采样帧截取、调整增益或转换 WAV 与 WEM | 写入，执行需确认及预检哈希 |
| `ae_soundbank_inspect` | 按编号查询音频库内 HIRC 对象和嵌入媒体 | 读取 |
| `ae_soundbank_extract` | 无损提取可以完整解码的内嵌 WEM | 写入，执行需确认及预检哈希 |
| `ae_bmd_inspect` | 分页查看预制件与地图对象、位置和引用 | 读取 |
| `ae_bmd_move` | 按绝对位置移动单个对象并另存场景 | 写入，执行需确认及预检哈希 |
| `ae_csc_inspect` | 查询复合场景元素、挂接与时间范围 | 读取 |
| `ae_csc_edit` | 调整复合场景时长和焦点并另存 | 写入，执行需确认及预检哈希 |
| `ae_vfx_inspect` | 查看特效组件和分画质参数 | 读取 |
| `ae_vfx_edit` | 按画质调整标量并另存特效 | 写入，执行需确认及预检哈希 |
| `ae_animation_retarget` | 跨骨架动作重定向并另存 | 写入，执行需确认及预检哈希 |
| `ae_animation_rider` | 骑手动作在挂接和同步模式间转换并另存 | 写入，执行需确认及预检哈希 |
| `ae_skeleton_inspect` | 骨架层级、绑定位置和逆矩阵检查 | 读取 |
| `ae_skeleton_edit` | 偏移单根骨骼并另存骨架和逆矩阵 | 写入，执行需确认及预检哈希 |
| `ae_kitbash_skin` | 查看网格蒙皮影响和异常权重 | 读取 |
| `ae_kitbash_set_weights` | 为指定顶点重设骨骼权重，可撤销与重做 | 写入，执行需确认及预检哈希 |
| `ae_animation_sample` | 动作片段信息、骨骼层级和指定帧的局部通道 | 读取 |
| `ae_animation_trim` | 按全局首尾帧裁剪动画副本 | 写入，执行需确认及预检哈希 |
| `ae_animpack_entries` | 分页查看动画包内部条目、大小和摘要 | 读取 |
| `ae_animpack_edit` | 提取、移除或替换动画包单个条目并另存 | 写入，执行需确认及预检哈希 |
| `ae_gltf_inspect` | 校验自包含 GLB 并统计默认场景的几何信息 | 读取和交换目录 |
| `ae_gltf_export` | 从已加载的 RMV2 或 WSModel 导出静态 LOD 0 到新 GLB | 写入和交换目录，执行需确认及预检哈希 |
| `ae_gltf_import` | 将 GLB 的默认场景导入为新的静态单级 RMV2 | 写入和交换目录，执行需确认及预检哈希 |
| `ae_vmd_tree` | 分页读取嵌套槽位、候选、挂点、概率及来源哈希 | 读取 |
| `ae_vmd_composition` | 解析默认或指定的候选，列出嵌套引用、实际来源和回退原因 | 读取 |
| `ae_vmd_issues` | 沿引用链追查缺失或无效的资源，可在当前已加载的 Pack 中查找同名文件 | 读取 |
| `ae_vmd_preview` | 渲染 VMD 组合的绑定姿势或指定动作帧，支持四视角图和同机位比较 | 读取，需已有 Kitbash 标签 |
| `ae_texture_preview` | 读取包中 DDS 或 PNG 的最大一级贴图和指定通道，返回 PNG 预览和元数据 | 读取 |
| `ae_texture_convert` | 在可编辑包中新建 PNG 或单级未压缩 BGRA8 DDS | 写入，执行需确认及预检哈希 |
| `ae_vmd_save_composition` | 将当前组合另存成新入口和按引用位置区分的嵌套 VMD | 写入，执行需确认及预检哈希 |
| `ae_vmd_edit` | 预检变体改动并另存副本 | 写入，执行需确认及预检哈希 |
| `ae_read_text` / `ae_read_bytes` | UTF-8 文本或 Base64 字节分页 | 读取 |
| `ae_list_editors` / `ae_list_tabs` | 可用编辑器、打开的文件及未保存标记 | 读取 |
| `ae_editor_capabilities` | 按编辑器 ID 查询入口、标签接口和已打开标签 | 读取 |
| `ae_editor_state` | 按标签查询文件和状态、关闭条件，可选导入预检 | 读取 |
| `ae_kitbash_scene` | 场景树、选择状态、LOD、参考来源、局部包围盒、顶点和索引计数 | 读取 |
| `ae_kitbash_preview` | 独立机位渲染当前模型，返回单图或四视角图、取景信息和可选像素差异 | 读取 |
| `ae_kitbash_geometry` | 分页或按编号查询一个网格的顶点、三角面和几何摘要 | 读取 |
| `ae_kitbash_edit_vertices` | 平移指定顶点或其主 UV，保留权重、法线与切线 | UI 和写入，执行需确认及预检哈希 |
| `ae_kitbash_edit_faces` | 从单个网格复制、拆分或移除三角面并重建索引 | UI 和写入，执行需确认及预检哈希 |
| `ae_check_model_dependencies` | 追踪变体候选、几何、材质和贴图的包来源并报告异常 | 读取 |
| `ae_kitbash_generate_lods` | 为选定部件补齐低精度网格或重建全部远景层级 | UI 和写入，执行需确认 |
| `ae_kitbash_material` | 查看可编辑或参考网格的材质、贴图路径和参数 | 读取 |
| `ae_kitbash_set_material` | 批量修改贴图、透明开关和发光材质参数，支持撤销 | UI 和写入 |
| `ae_kitbash_sync_material` | 将近景材质的指定属性同步到远景网格，支持撤销 | UI 和写入，执行需确认及预检哈希 |
| `ae_kitbash_save_model` | 预检或另存模型、几何和材质 | UI 和写入，落盘或写入 Pack 需确认及预检哈希 |
| `ae_kitbash_select` | 替换当前对象选择，空数组清除选择 | UI |
| `ae_kitbash_copy` | 将参考或可编辑网格复制到已有可编辑 LOD | UI 和写入 |
| `ae_kitbash_transform` | 对指定网格应用三轴缩放、旋转和平移 | UI 和写入 |
| `ae_kitbash_merge` | 合并兼容网格，返回新节点 ID | UI 和写入并显式确认 |
| `ae_kitbash_undo` | 按返回的 undoId 撤销当前服务会话的栈顶 MCP 改动 | UI 和写入 |
| `ae_kitbash_redo` | 按原 undoId 重做本会话刚撤销的下一条改动 | UI 和写入 |
| `ae_load_pack` | 从交换目录加载只读参考包，要求游戏资源已加载 | UI 和交换目录 |
| `ae_open_asset` / `ae_select_tab` | 打开或切换编辑器标签 | UI |
| `ae_open_editor` | 不带文件新建内置工具菜单编辑器标签 | UI |
| `ae_close_tab` | 关闭本会话创建且未换文件的标签 | UI 并显式确认，未跟踪或已撤销的特例另需写权限及对应参数 |
| `ae_import_into_tab` | 向兼容标签导入参考模型，检查 Kitbash 参考组是否增加 | UI 和写入 |
| `ae_create_pack` | 新建内存 MOD Pack 并设为当前编辑目标 | 写入 |
| `ae_write_text` / `ae_replace_text` | UTF-8 新建、整文件替换或唯一片段替换 | 写入 |
| `ae_copy_asset` | 复制到目标 Pack 的相对路径 | 写入 |
| `ae_project_copy` | 批量复制并合并重复请求，可展开模型依赖、跳过相同目标和恢复中断任务 | 写入，执行需确认及预检哈希 |
| `ae_project_verify` | 按路径与 SHA-256 清单核验工程或重新加载的 Pack | 读取 |
| `ae_import_asset` / `ae_export_asset` | 在交换目录与 Pack 之间传递解码后的原始文件 | 写入和交换目录 |
| `ae_save_pack` | 保存普通 Pack 或从文件夹工程构建新 Pack | 写入并显式确认，新输出另需交换目录 |

## Kitbash 调用约定

- [网格操作](Editors.AssetEditorMCP/KitbashEdits.cs) 要求目标是当前 Kitbash 标签。用 `tabId` 和 `nodeIds` 明确目标，避免依赖鼠标选择。同一网格 ID 只能列一次。选择、变换和合并只接受可编辑网格。复制可以读取参考，默认复制到 LOD 0，保留原网格。带权重的网格要求目标 LOD 现有网格的骨架名称匹配。
- [变换](Editors.AssetEditorMCP/MeshTransform.cs) 使用 `RenderedMeshPose` 计算每个顶点的世界坐标变换并转换回绑定空间。各参数均为三个数的数组。先执行正数 `scale`，再按 X、Y、Z 顺序执行 `rotationDegrees`，最后按 AE 世界单位应用 `translation`。默认 `pivot` 为这组网格世界包围盒中心。未指定的参数保持单位变换。节点 ID 不变，未列出的 LOD 不受影响。
- 合并需要 `confirm=true`，要求同一父节点、相容的材质、绑定、坐标变换及顶点格式，并遵守 AE 的顶点上限。合并成功后改用 `nodeIds` 中的新 ID。复制、变换和合并各注册一个 `IRedoableCommand`，使用 `CommandManager` 的撤销与重做机制。`ae_kitbash_undo` 校验栈顶命令的唯一标识，拒绝越过其他编辑。超时或外部修改后先重读场景。
- [模型预览](Editors.AssetEditorMCP/KitbashPreview.cs) 使用隔离的相机和渲染队列，只绘制可见网格。默认方图边长 `size=512`，可选 128 至 768。`yaw` 与 `pitch` 使用度，默认 15 和 5，俯仰角范围为 −89 至 89。零角度从 +Z 方向看向模型。默认自动取景，显式传入 `center` 和 `distance` 可固定机位。`includeReferences` 默认开启。返回的 `structuredContent` 含机位、宽高、网格数量和 SHA-256，`content` 含 JSON 文本及 `image/png` 图像块。图片超过 1,500,000 字节时请减小边长。

## 批量复制与核验

- [批量复制](Editors.AssetEditorMCP/ProjectCopy.cs) 使用当前已加载的文件内容。`files` 接受 一个或多个 `{packId,path,targetPath?}`。目标必须是已选中的可编辑包。计划与回执可分页，提交前按完整清单重新核验。
- `includeDependencies=true` 使用[模型依赖检查](Editors.AssetEditorMCP/ModelDependencies.cs) 追踪 VMD、WSModel、RMV2 和材质。保持原路径，不自动复制游戏包中的依赖。显式选中的入口仍参与复制。引用其他包的非游戏依赖时需要 `includeExternal=true`，已存在于目标包的依赖可直接核验。循环、缺失、被忽略和格式异常等问题需先处理。
- 同目标且同内容的请求合并。不同路径即使内容相同也保留，`duplicateOfIndex` 指向首个相同内容的条目，编号从零开始。相同目标对应不同来源内容时拒绝整次请求。新建路径若与其他已加载包重名会标记 `overrides`。不会覆盖目标包内的已有文件。
- `planSha256` 包含请求、目标身份、写入方式、来源与文件现状。`manifestSha256` 只绑定按路径排序的 `receipt`，每项含归一化的 `path` 和预期的 `sha256`，可在重新加载后使用。`resumeSha256` 可要求重新规划时保持该清单不变。预检、确认及恢复均不需要在磁盘保存任务状态。
- 确认后按路径排序依次写入、逐文件回读并最终核验整份清单。中断返回 MCP `isError=true`，保留结构化数据和 JSON 文本中的 `state="interrupted"`、`completed`、`failedPath`、`receipt` 和恢复提示。失败路径可能已经写入，应先查验。成功写入的其他文件不会自动撤回。核验时 `matching`、`missing`、`changed` 和 `excluded` 分别统计匹配、缺失、内容不同和打包排除项。
- [工程回归](Test.AssetEditorMCP/ProjectCopyTests.cs) 用 AE 原生文件新增事件模拟另一个操作在第一项写入后占用第二个目标。核验两份已有文件，重新规划后仅补最后一份。另测目标冲突、来源过期、重名路径归并、跨包依赖、工程元数据、磁盘变化及重新加载后的逐项核对。

## 静态 GLB 互通

- [适配层](Editors.AssetEditorMCP/NativeGltf.cs) 从 AE 插件目录记录取得已加载的内置 `gltf` 程序集。按公开签名调用 `RmvToGltfStaticExporter`，用独立服务作用域和内存接收器代替会弹窗的文件保存器，禁用导出材质和贴图。导入用 SharpGLTF 解析同一份字节，再用 AE 的 `RmvMeshBuilder.Build` 在内存中生成 RMV2 V7。插件未启用或版本不兼容时 glTF 调用报错，其他功能仍可用。
- [文件处理](Editors.AssetEditorMCP/Gltf.cs) 只接受交换目录下的单个新输出名或已有输入名。导出 WSModel 时按已加载包的优先级解析几何，计划包含两份源哈希。沿用 AE 坐标约定进行 X 轴镜像并转换绕序，导入应用节点世界矩阵。计划摘要绑定工具、交换位置、来源及实际生成内容。导出独占创建并读回，导入只新增文件并逐字节回读。预检不写文件。工具不调用外部建模脚本。
- [输入校验](Editors.AssetEditorMCP/GlbValidation.cs) 验证 GLB 2.0 头、JSON 和内嵌二进制段、缓冲区大小、节点树与实例总量。节点树深度不超过 64 层，并检查展开内存。接受三角形、条带和扇形。拒绝 URI、稀疏访问器、压缩几何、GPU 实例化、关节、动画和形态目标。内嵌图片和材质可计数，导入不写入贴图与材质。导入后的外观需要另行处理。
- [往返回归](Test.AssetEditorMCP/GltfTests.cs) 比较源文件和重建文件的顶点位置、主 UV、索引绕序，并覆盖重复输出、摘要过期、损坏输入和越界引用。在已构建的测试目录中，设置 `AE_MCP_BLENDER_EXE` 为 Blender 可执行文件的绝对路径，设置 `AE_MCP_TEST_ARCHIVE` 为测试包绝对路径，再运行 `dotnet test .\Test.AssetEditorMCP -c Release --no-build --no-restore --filter FullyQualifiedName~BlenderGlbExchange`。该显式测试以工厂设置启动离线后台进程，使用临时用户目录和[测试脚本](Test.AssetEditorMCP/Clients/blender_exchange.py) 移动网格，回到 AE 核对实际位移。正常使用无需安装 Blender。

## 贴图格式与转换

- [贴图工具](Editors.AssetEditorMCP/Textures.cs) 直接读取指定包中的 2D 资产。每边最多 16,384 像素，并检查可用内存。支持静态 PNG，WPF 解码时忽略内嵌色彩配置文件。源位深、色彩元数据和材质语义不随转换保留。
- DDS 先核对头部、尺寸、层级和数据长度。支持紧密排列且带标准通道掩码的 BGRA8。压缩输入复用 AE 所依赖的 Pfim。允许的候选编码为 DXT1、DXT3、DXT5、ATI1、ATI2、BC4U、BC5U 及 DX10 头的 DXGI 71、72、74、75、77、78、80、83、98、99。仍须解码器支持并返回可处理的像素布局。未覆盖所有变体。拒绝数组、立方体和体积贴图。只解码最大的一级。
- 预览按像素中心就近采样，保持宽高比。直接输出的 PNG 不超过 1,500,000 字节，超出时减小 `size`。`sourceWidth`、`sourceHeight`、`format`、`mipLevels` 和 `sourceSha256` 描述输入，`width`、`height`、`bytes` 和 `sha256` 描述实际返回图像。
- 预检用完整尺寸生成输出并计算 `planSha256`，绑定来源、目标、格式、文件内容和写入方式。提交时重新生成并检查。输出路径必须未被占用，禁止覆盖或写入打包忽略项。复用 [Pack 写入和回读](Editors.AssetEditorMCP/PackEdits.cs)。
- [贴图回归](Test.AssetEditorMCP/TextureTests.cs) 覆盖单独通道、透明像素、非正方形尺寸、PNG 转 DDS 再转 PNG、独立解码器回读、DXT1 已知颜色、无效尺寸、层级、截断和目标冲突。战锤 3 用例在临时工程中把游戏 DDS 转为 PNG，比较两者预览的全部 BGRA 像素，并核对源文件哈希。

## 多视角与像素对比

- [通用预览](Editors.AssetEditorMCP/KitbashPreview.cs) 为 Kitbash 和 VMD 共用。单视角 `size` 为 128 至 768。`multiView=true` 时 `size` 为 256 至 768 的偶数，表示整张 PNG 边长，四格各占一半边长。使用同一中心、距离、俯仰角和姿势，每次增加 90° 水平角重新渲染。`views` 按行排列，`x`、`y` 是各格左上角在整图中的像素坐标。不会写文件或改动视口相机。
- [取景检查](Editors.AssetEditorMCP/PreviewFeedback.cs) 将每个当前姿势的世界顶点投影到相机裁剪空间。`framing.vertices` 包含被遮挡的顶点，`outsideFrame` 为超出取景范围的数量，不能据此判断透明、遮挡、穿模或绑定是否正确。
- `compareTo` 使用前次返回的 `previewId`。服务会话、标签、尺寸、视角数量、俯仰角和起始水平角必须相同。未传中心与距离时沿用基准机位，显式传入时必须一致。允许对比不同模型、动作帧或 LOD。最多缓存 6 张 BGRA 图在 AE 内存中，按渲染顺序淘汰，超过 5 分钟后不可引用并在下一次预览时清除。标识失效或相机不匹配会报错。
- 每格 `difference` 统计 RGB 任一通道绝对差大于 8 的像素数和占比。`bounds` 表示这些像素在格内的最小外接矩形，原点为该格左上角，零变化时省略。着色、光照和微小渲染差异也可能导致非零计数。[回归测试](Test.AssetEditorMCP/PreviewFeedbackTests.cs) 独立解码实际 PNG，逐格核对差异、范围和单机位输出。

## 几何编辑与历史

- [几何查询](Editors.AssetEditorMCP/KitbashGeometry.cs) 支持 `vertices` 和 `faces`。`offset` 从 0 开始，`limit` 默认为 50，最多 200。按返回的 `nextOffset` 续读，或直接传 1 至 200 个互异的 `ids` 按指定顺序读取。`position`、面重心和面积采用局部绑定空间。`worldPosition` 使用当前姿势。几何摘要覆盖顶点和索引内容、长度、格式及骨架名。跨页时核对 `sourceSha256`，变化后重新选取编号。
- 编辑只接受当前标签内未共享几何的单个可编辑网格。一次可选 一个或多个互异编号。预检与提交均须携带 `sourceSha256`。提交再加 `confirm=true` 和 `expectedSha256=planSha256`，绑定标签、节点、几何、操作、编号集合和位移参数。查询和预检不修改选择。更换节点、编辑或重新载入后应重新读取。
- `translation=[x,y,z]` 作用于局部顶点，`uvOffset=[u,v]` 只平移第一组 UV。`partiallySelectedFaces` 为部分顶点被选中的三角面数。拒绝超出半精度范围的结果及量化后新塌缩的三角面。保留原始法线和切线，不能保证形变后的光照正确。
- 面编辑限无外部挂接的叶网格。按原顺序压紧顶点并重映射索引，保留材质、权重与三角面绕序。`copy` 只返回新增节点，原件仍可用。`split` 依次返回剩余部分和选中部分。`remove` 只返回剩余部分。后两者替换原节点且必须留下面。其他 LOD 保持不变。
- [历史保护](Editors.AssetEditorMCP/KitbashHistory.cs) 以标签内的 `CommandManager` 为单位。通过宿主公开的栈事件、命令实例的重做回调和栈顶提示核对顺序。重做仅接受同一 stdio 会话通过 MCP 撤销的下一步。原生命令、原生撤销或重做、回放失败会中断可重做序列。重连后原标签的历史仍可在 AE 中操作。另存文件不在撤销范围内。
- [几何回归](Test.AssetEditorMCP/KitbashGeometryTests.cs) 检查失效摘要、参考网格保护、跨会话与跨标签误用、同标题的原生命令、撤销和重做、RMV2 另存重开后的逐面索引和其他 LOD。战锤 3 离屏用例拆分头部网格，再平移分出的顶点，逐个核对法线、UV、骨骼编号和权重，最后回退到拆分前的几何。

## 自动生成 LOD

- [生成逻辑](Editors.AssetEditorMCP/KitbashLods.cs) 接收当前 `tabId` 和明确的 `nodeIds`，只接受可编辑的 LOD 0 部件。默认向每个原有低精度层级追加副本，适合刚从参考组复制到 LOD 0 的部件。保留原有低精度网格和材质。当前标签内对同一来源重复追加会被拒绝。重新打开后节点 ID 和生成记录都会重置，先核对场景，避免重复添加已有部件。
- `rebuild=true` 要求传入全部 LOD 0 网格 ID，按近景模型中的顺序生成各级副本，替换低精度层级中的旧网格和分组。多级模型保持层级数、切换距离和质量。单级模型也要求全部 ID，默认生成三组低精度网格。扩展单级模型时使用 [AE 默认距离](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/Editors/Kitbashing/KitbasherEditor/Services/SceneSaving/GeometrySaveSettings.cs)，RMV2 V6 从 100、200、400、500、600 中依次取值，后续版本从 10 开始逐级增加 10，最后一级取 10,000。
- `ratios` 是严格递减的三角面保留比例，每个值大于 0 且不超过 1，逐级以 LOD 0 为基准。支持 1 至 4 个低精度层级。省略比例时，追加模式先计算各级原有三角面数与 LOD 0 未选部件三角面数的比值。序列有效时 `ratioSource=authored`。无法计算、重建整模或扩展单级模型时用 AE 默认值 `[0.65, 0.3, 0.1, 0.03]` 对应的前几项，返回 `aeDefaults`。自定义时返回 `explicit`。
- 首次调用返回估算值。传 `confirm=true` 才执行。按单个部件调用已加载的 Kitbash [原生减面器](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/Editors/Kitbashing/KitbasherEditor/Services/SceneSaving/Lod/MeshDecimatorIntegration/DecimatorMeshOptimizer.cs)，保留各自的材质、顶点格式和骨骼绑定。极小部件、关闭减面的部件、比例为 1 或减面结果为空及部分无效结果会保留原精度，ID 列在 `unreducedNodeIds`。实际面数可能偏离目标，以返回结果为准。按未减面副本估算总量，适用下方导出规模限制。生成的各级网格使用同一个撤销 ID。
- `ae_kitbash_preview` 增加可选整数 `lod`。指定时忽略该层级自身的隐藏开关，仍遵守模型、子分组和网格的可见性，排除参考组。返回 `triangles`、`visibleMeshes` 和机位信息。未指定时维持原先的可见场景预览。若多个 LOD 在场景里同时可见，建议指定层级分别比较。

## 跨 LOD 材质同步

- [同步接口](Editors.AssetEditorMCP/MaterialSync.cs) 要求当前标签、一个可编辑的 LOD 0 源和 一个或多个可编辑远景目标。源和目标的 AE 材质类型必须一致，暂不支持建筑混合。省略 `targetNodeIds` 时，每个远景层级都必须有唯一匹配。显式指定时可只改部分层级。
- `match=generated` 表示同一场景中生成的网格仍保留来源 ID。`match=material` 表示按载入的材质路径唯一匹配，同路径末尾 `_weighted2_alpha_on` 与 `_weighted4_alpha_on` 视为同组，`alpha_off` 单独成组。关闭重开后生成关系失效，新导出的独立材质路径也可能不匹配。此时从场景树查询目标 ID，使用 `match=explicit` 对应的显式指定方式。
- `slots` 默认包含源的所有可用非空贴图槽。空数组只同步参数，`includeAlpha` 和 `includeEmissive` 默认均关闭。发光参数同时包含强度和 RGB。`patch` 表示拟写入的字段，`items` 列出每个目标的 `previous` 和 `willChange`。提交时用原参数、`confirm=true` 和 `expectedSha256=planSha256` 复核。仅对不同的网格生成一条 AE 可撤销命令，全部相同时 `applied=false`。

## VMD 组合与预览

- [组合查询](Editors.AssetEditorMCP/VariantComposition.cs) 由 `packId` 和 `path` 定位入口。沿用 [AE 组合解析器](https://github.com/donkeyProgramming/TheAssetEditor/blob/c4e82b8c1e552ff5e7cadd789fe5c1e48e2cbfbd/GameWorld/GameWorldCore/GameWorld.Core/Services/VariantMeshCompositionResolver.cs) 的顺序，先尝试内联网格，再尝试外部引用。用 AE `ModelAssetResolver` 解析模型和材质，保留 XML 节点编号。候选本身或其后代有可用模型时选中，失败的分支不会混入结果。引用按当前游戏的有效覆盖顺序查找，入口本身仍来自指定包。忽略游戏的随机概率分配。
- `items` 包含每份 VMD 的根和选中分支上的槽位。`entryId` 和 `parentEntryId` 用于本次展开后的树，`nodeId`、`candidateNodeIds` 和 `selectedNodeId` 只适用于当前行的 `definition` 文件。`reference` 是引用目标，`geometry` 是实际几何。来源包含 `packId`、`packName`、`path` 和是否为游戏包的 `game` 标记。`status` 取 `root`、`default`、`fallback`、`explicit`、`empty` 或 `unresolved`。失败详情见 `warnings`。`hidden` 反映 AE 默认隐藏的 `stump_` 槽位及其后代。
- `summary` 汇总所有页。`visibleModels` 是排除隐藏槽后的模型实例数，渲染器还会排除无法绑定或显示的部件。每页默认 50 行，最大 100。递归引用最多 32 层，内联和外部嵌套合计最多 96 层。遍历按内存预算检查。未选中分支的完整依赖检查另用 `ae_check_model_dependencies`。
- `nodePath` 先列出每次进入外部 VMD 的引用节点编号，最后是当前文件内的 `nodeId`。例如 `[6, 2]` 表示从入口文件第 6 个节点进入外部文件，再定位其第 2 个节点。每个槽位还有一个 `slotKey`，根据沿途变体的路径、会话内 Pack 标识、源文件 SHA-256、引用节点和槽位编号生成。分页或其他分支的行数变化不影响它。重载 Pack、切换实际来源或修改沿途变体后，应重新查询。这个标识不校验模型或贴图内容。
- 查询、预览、诊断共用 `choices`。每项使用目标槽位的 `slotKey` 和该行候选中的一个 `candidateNodeId`。保留到达该槽位所需的父级选择。入口文件可继续传 `sourceSha256` 和 `candidateNodeIds`。两种参数每个槽位只能指定一次。过期标识、候选与槽位不符或分支不可达时请求失败。省略选择即恢复默认。无法解析的显式选择会使查询或预览报错，诊断仍可查看失败原因。
- [引用诊断](Editors.AssetEditorMCP/VariantIssues.cs) 记录本次解析尝试过的候选，包含回退前的失败项、循环引用、无效模型、材质绑定和缺失贴图。组合查询及预览的 `composition` 均给出 `issueCount` 和至多三条 `firstIssues`。`ae_vmd_issues` 按出现顺序返回 `total`、`missing`、`selected`、`items` 和可选的 `nextOffset`，默认每页 10 条，最多 50 条。一次解析最多记录 16,384 条。`selected` 汇总留在选中分支上的问题数，单项的同名布尔值指示是否属于该分支。隐藏和挂点绑定仍会影响最终显示。
- `trace` 依次列出变体、模型、中间引用文件和异常目标的路径。用 `definition`、`sourceNodeId` 和 `nodePath` 定位来源，`from` 是直接引用文件。按问题类型可附带 `lod`、`part` 或 `textureSlot`。显式设置 `findMatches=true` 时，每页上限降至 10 条，仅为缺失项查询同名文件。文件名去掉扩展名后不足三个字母或数字时返回 `sameName.skipped`。在当前游戏已加载的 Pack 中按文件名完整匹配，同路径只保留优先级最高的来源。最多列出五条，更多时设置 `sameName.truncated=true`。结果不校验内容和可替换性，不改写引用。
- [组合预览](Editors.AssetEditorMCP/VariantPreview.cs) 需要已有 Kitbash 的 `tabId`。调用 AE 的 `Rmv2ModelNodeLoader` 临时创建独立网格，在单独的相机和渲染队列中绘制，最后释放几何资源。`size` 为 128 至 768，默认 512。`yaw` 和 `pitch` 默认 15° 和 5°。`lod` 从 0 开始，层级不足的模型取最后一级。所有可见模型都缺少指定层级时返回错误。
- 使用第一个无挂点且带骨架的模型作为主体。默认显示绑定姿势。传入 `animationPath` 后按当前生效的 `.anim` 和 `frame` 采样一帧，默认第 0 帧。使用 AE 的 `AnimationClip`、`AnimationSampler` 和骨骼挂接变换。要求动作与主体骨架同名，暂不支持不同主体骨架的混合动作。每个骨架或动作动画解析采用统一的帧与骨架检查。
- 返回的 `composition.pose` 记录动作来源、帧号和总帧数。`composition.rendered` 记录实际网格及其来源。无法解析骨骼挂点时省略对应部件并在 `composition.warnings` 报告。仅采样已加载的独立动作文件，不模拟游戏状态机、物理或随机外观。预览不导入参考，不修改动画播放状态，不保存输出。

## 另存试穿组合

- [组合另存](Editors.AssetEditorMCP/VariantSave.cs) 复用组合查询的候选解析，要求来源 `packId`、`path`、`sourceSha256`、当前选中的可写 `targetPackId` 和新的 `targetPath`。`choices` 和 `candidateNodeIds` 的规则与组合查询相同。省略选择时固化默认组合。操作只读取包内文件，不能保存 Kitbash 标签中未写入包的修改。
- 每个保留分支上的非空槽位仅留下一个候选。空槽和隐藏槽保留。没有可用模型或仍有非空槽位完全无法解析时停止，使用 `ae_vmd_issues` 查询原因。已成功回退的槽位保留实际选中项。`selectedSlots` 和 `fallbacks` 分别统计保留的候选和发生回退的槽位，`sourceIssueCount` 包括被舍弃的失败尝试。
- 保留入口 XML 和每个嵌套引用的独立副本，按遍历顺序在入口同级的 `<文件名去扩展名>_parts` 目录生成 `part_001.variantmeshdefinition` 等文件。只改写通向这些副本的 `model` 或 `definition`，保留模型和材质引用、概率、挂点、未删除分支的元数据与注释。不把姿势、相机或材质烘焙到 XML。每个文件遵循 VMD 编辑的格式限制。含输入和输出按运行时内存检查。
- 预检返回 `files`，其中 `source` 是原始来源，`route` 是逐层进入该文件的原始引用节点编号，入口为 `[]`。每份副本须使用未占用且可打包的路径。检查已解析的来源 XML，避免新文件补上缺失候选而意外改变原组合。`dependencies` 检查拟写入的副本及其依赖。遇到缺失、无效、被覆盖或被排除的依赖时 `canWrite=false`。其他 Mod 的引用可保留，但会标记 `external`，并使 `dependencies.ready=false`，使用 `modelPaths` 打包时依然拦截。
- `planSha256` 绑定目标 Pack、输出清单、每次引用的来源及内容哈希、候选选择和依赖检查记录。该哈希不覆盖外部模型及贴图的全部字节。写入需重复原始参数并传 `confirm=true` 和 `expectedSha256=planSha256`。先写子文件，最后写入口，逐个回读验证。普通 Pack 等待另行保存，文件夹工程立即落盘。多文件写入没有事务回滚，遇到 I/O 错误可能留下部分文件，按预检清单检查后再操作。

## VMD 编辑

- [变体接口](Editors.AssetEditorMCP/VariantTools.cs) 只读已载入包内的 UTF-8 XML。`ae_vmd_tree` 以前序遍历为 `VARIANT_MESH`、`SLOT` 和 `VARIANT_MESH_REFERENCE` 从 1 开始编号，根的 `parentId` 为 0。引用的文件需单独读取。分页默认 50，最大 100。每份 保留 XML 深度与内存检查。
- `ae_vmd_edit` 使用 `sourceSha256` 固定来源，一批 同一批操作都使用原始编号。`set` 可修改网格的 `model`、`imposterModel`、`decalDiffuse`、`decalNormal`，槽位的 `name`、`attachPoint`、`probability` 或引用的 `definition`。概率取 0 到 1，挂点、远景替身和贴花可传空串清除。
- 在网格上用 `addSlot` 添加有名称的槽位，可带一个 `model` 或 `definition`。在槽位上用 `addMesh` 或 `addReference` 追加候选。`remove` 移除整棵子树，禁止删除根、同时修改已移除子树或重复设置同一节点。解析和写回后均使用 AE 读取器验证。保留未改的属性、注释与元数据，XML 序列化可能改变空白和引号。
- 目的地必须是已选中的可编辑 Pack 中未占用的新路径。预检的 `planSha256` 包含来源、目标、输出哈希和依赖检查明细。确认后写入并逐字节回读。文件夹工程立即落盘。已写入的变体副本不属于 Kitbash 撤销历史。

## 模型依赖检查

- [检查器](Editors.AssetEditorMCP/ModelDependencies.cs) 使用 `packId` 和包内 `path` 定位入口。`.wsmodel` 检查几何、每个 LOD 和部件的材质绑定、材质 XML 中的贴图和分号分隔的贴图列表，并检查未被外部材质覆盖的内嵌贴图槽。`.rigid_model_v2` 入口只读内嵌材质，检查外部覆盖请指定对应的 WSModel。`.xml.material` 也可单独检查。按引用计数，同一材质被多次绑定时只展开一次贴图。
- `.variantmeshdefinition` 入口递归检查所有槽位候选、嵌套变体、替身模型和贴花。无扩展名的贴花按 `.dds` 查找。循环引用和超过 32 层的引用会报告异常。战锤 3 与三国的 WSModel 按 AE 金属粗糙度材质处理。显式 `MaterialMap` 覆盖内嵌 `Specular` 和 `Gloss`，`BaseColour` 覆盖内嵌 `Diffuse`。仍然校验 XML 显式列出的贴图。
- `ae_check_model_dependencies` 返回 `summary` 和分页的 `items`。`issuesOnly=true` 仅筛选明细，不改变汇总。`limit` 为 1 至 100，默认 50，后续页用 `nextOffset` 作为 `offset`。每条记录按需包含路径、引用方、贴图槽、LOD、部件序号、包 ID 和原因。按各入口核对 LOD、部件和材质绑定。
- `local` 表示当前包提供，`game` 表示游戏提供。另一个 Mod 提供时为 `external`，本包文件被其他包覆盖时为 `shadowed`。`missing`、`ignored`、`invalid` 分别表示缺失、打包时排除或解析异常。`summary.ready` 只在所有引用均由本包或游戏提供且没有上述异常时为真。依赖检查确认文件存在并检查部分格式错误，不逐张解码 DDS，也不检查着色器、动画、游戏实际加载顺序或游戏渲染。
- 模型另存预检会把待写入文件视为目标包内容，返回 `dependencies`，将检查记录纳入计划哈希。依赖警告不阻止另存工作副本。`ae_save_pack` 可指定 `modelPaths` 中指定入口，写包前重新检查，任意入口未就绪就中止。未传该参数时不主动遍历整个工程。对于刻意依赖其他 Mod 的项目，应先核对外部来源。

## 材质和模型文件

- [材质接口](Editors.AssetEditorMCP/KitbashMaterials.cs) 读取单个 `nodeId`。`source` 表示加载时的外部材质，`textures` 按槽位返回 `path`、`enabled` 和 `resolved`。修改时传入 `nodeIds`。`textures` 使用槽名到 DDS 包内路径的映射。金属度材质支持 `BaseColour`、`MaterialMap`、`Normal`、`Mask`，高光材质支持 `Diffuse`、`Specular`、`Gloss`、`Normal`、`Mask`。实际可选项以读取结果为准。发光材质另支持 `Emissive` 贴图、非负 `emissiveStrength` 和三个 0 至 1 分量的 `emissiveTint`。`useAlpha` 控制透明开关。全部目标在副本上通过检查后，按一次 AE 命令替换材质。
- 新贴图须能从已加载的包解析，UTF-8 路径最多 255 字节且不含 `&`。先检查 DDS 文件头、最大 8192 × 8192 的尺寸和 mip 层数，再用 AE 解码为 RGBA32。贴图文件自身不变。
- [另存接口](Editors.AssetEditorMCP/KitbashSave.cs) 只操作从 `.wsmodel` 或 `.rigid_model_v2` 打开的当前 Kitbash 标签。以主模型已有 LOD 为准，保留原几何版本。按 LOD 和部件顺序在独立顶点及索引数组上归一化权重和切线，使用 AE 的材质与几何序列化器重新生成 RMV2。按 RMV2 单网格索引格式检查容量。各级须非空且连续。除单级模型扩展外，LOD 数量应与来源相同。不处理建筑混合材质、外部骨骼挂接和未烘焙的场景变换。
- 建议输出 `.wsmodel`。几何使用同名 `.rigid_model_v2`。与载入时顶点格式及模板序列化内容相同的材质沿用原文件，其他材质按当前游戏的 AE 模板写到 `materials\<模型名>\`，每个新文件带路径摘要、LOD 和部件序号。模板未涵盖的自定义着色器和额外参数可能丢失。贴图及沿用材质需要由游戏或其他依赖提供。带外部材质绑定或发光效果时拒绝单独另存 `.rigid_model_v2`。普通 RMV2 另存也会重建几何及材质，无法保证二进制一致。
- 预检返回 `files` 中每个新文件的路径、大小、SHA-256，另有 `reusedMaterials` 和 `meshesPerLod`。`planSha256` 绑定本次标签、目标包、文件清单及沿用材质的哈希。再次调用时传入 `confirm=true` 和对应的 `expectedSha256`。插件重新生成并检查整个计划，拒绝已有、被排除或冲突的路径。单次调用 AE 批量写入，最后写 WSModel，再逐项回读。文件夹工程按文件依次写入，若中途磁盘故障可能保留部分结果。请按预检清单检查，不要直接重试覆盖。
- 另存不重定向当前标签，也不清空撤销记录和未保存标记。`ae_save_pack` 仍要求 `confirm=true`，默认拒绝任何未保存标签。仅在 UI 和写入均启用、且向交换目录输出新包时，允许使用 `packFilesOnly=true` 明确排除未保存标签。结果中的 `excludedUnsavedTabs` 指示这次是否存在被排除的未保存编辑。

## 边界与升级

搜索按文件名进行，游戏包和数据库搜索要求查询至少含三个字母或数字。搜索和场景每页最多 200 项。单个资源的字节上限取决于 CLR 数组和实际可用内存。每次返回最多 65536 字节或 UTF-16 代码单元，遇到代理对时保证字符完整。整段写入或替换片段最多 256 KiB。UTF-8 BOM 会保留。搜索、解析和保存等宿主操作在 Dispatcher 上执行，宽泛查询和大型 Pack 可能使界面暂时等待。

升级时先核对上游提交及 `Editors/Plugin.props`、`IPackFileService`、`EditorDatabase`、Kitbash 编辑器 ID、`SpecialNodes` 和格式读取器。更新子模块后重新构建，确认宿主依赖采用同一配置，检查清单版本、来自真实文件夹的加载和打包回读。测试宿主只运行本插件的启动任务，不启动更新器或真实桌面输入。可见界面、实际游戏库性能和用户工作流需单独验收。
