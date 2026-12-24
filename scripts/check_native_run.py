"""Verify a pinned stdio regression run. Keep discovery, dispatch and effect checks separate."""
import argparse
import collections
import csv
import hashlib
import json
import re
import zipfile
from pathlib import Path

from audit_editor_api import IDS, ROOT

GROUPS = ("projects commands services dialogs catalog data ui more pack extended copies lower bind panels details "
          "extras special model assets tracks views admin wwise roundtrip elements framing native end batch").split()


def require(ok, detail):
    if not ok:
        raise SystemExit(detail)


def read(path):
    return path.read_text(encoding='utf-8-sig')


def table(path, rows):
    with path.open('w', encoding='utf-8-sig', newline='') as output:
        csv.writer(output, lineterminator='\n').writerows(rows)


def check(folder, archive, output):
    plugin = folder / "installed/asset-editor-mcp"
    with zipfile.ZipFile(archive) as z:
        version = json.loads(z.read("plugin.json").decode("utf-8-sig"))["version"]
        require(set(z.namelist()) == {p.relative_to(plugin).as_posix() for p in plugin.rglob('*') if p.is_file()},
                'Installed file list differs from the archive')
        for name in z.namelist():
            require(z.read(name) == (plugin/name).read_bytes(), f'Different bytes in {name}')
    pid = read(folder/'real.pid').strip()
    for stamp in ['private-guard/active.pid', 'clean.pid']:
        require(read(folder/stamp).strip() == pid, f'Stale {stamp}')
    expected = set(re.findall(r'= new\("(ae_\w+)"',read(ROOT/'Editors.AssetEditorMCP/Capabilities.cs')))
    calls = collections.defaultdict(list)
    native = collections.Counter()
    queued = collections.Counter()
    for group in GROUPS:
        log = folder / f'live_{group}.log'
        require('PASS ' in read(log) and 'Traceback' not in read(log), f'Unfinished {group}')
        header, *rows = map(json.loads, read(log.with_suffix('.jsonl')).splitlines())
        require(str(header["pid"]) == pid and header["version"] == version and set(header["tools"]) == expected,
                f'Stale server, schema or PID in {group}')
        for row in rows:
            calls[row["tool"]].append((group,row))
            if row['tool'] == 'ae_native_call' and row.get('confirm'):
                ident = re.sub(r'^dialog/[0-9a-f]{32}/','dialog/{dialogId}/',row['native'])
                ident = re.sub(r'^view/[0-9a-f]{32}/','view/{modelId}/',ident)
                native[ident] += 1
                if row.get('queued'):
                    queued[ident] += 1
    require(set(calls) == expected, f'Missing or unexpected tools: {set(calls) ^ expected}')
    require('PASS open_project native watcher and roundtrip' in read(folder/'live_projects.log'),
            'Missing on-disk synchronization check')
    require('COLD ZERO PACKS 0' in read(folder/'live_projects.log'), "No cold start")
    require('PASS NATIVE 41 actions 47 synchronized 5 refusals' in read(folder/'live_native.log'), 'Native Git coverage incomplete')
    require('PASS CAMPAIGN' in read(folder/'live_services.log'), 'Campaign data was not verified')
    require('PASS BATCH 5' in read(folder/'live_batch.log'), 'Batch tab effects not verified')
    dialogs = read(folder/'live_dialogs.log')
    require('PASS SESSION OWNERSHIP' in dialogs, 'Cross-session dialog ownership check missing')
    windows = set(re.findall(r'^VERIFIED (\w+)$', dialogs, flags=re.M))
    require({'OpenSettingsDialogCommand','OpenAboutWindowCommand','OpenAudioProjectConverterWindowCommand',
             'OpenAudioProjectMergerWindowCommand','OpenNewAudioProjectWindowCommand',
             'OpenDialogueEventMergerWindowCommand'} <= windows, 'Missing dialog check')
    require(f'PASS DIALOGS {len(windows)}' in dialogs and sum(queued.values()) == len(windows) and
            native['dialog/{dialogId}/close'] == len(windows), 'Unverified window lifecycle')
    project = {row['action'] for _,row in calls['ae_project_action'] if row['confirm'] or row['action'] in ('recent','settings')}
    require(project >= set('create build configure settings importPack reference openPack recent reopen clearRecent openGame'.split()),
            f'Unexpected project coverage: {project}')
    tools = [['工具','成功返回次数','其中确认调用','测试分组']]
    for name,entries in sorted(calls.items()):
        tools.append([name,len(entries),sum(bool(row['confirm']) for _,row in entries),
                      ' '.join(sorted(set(group for group,_ in entries)))])
    previews = json.loads(read(folder/'previews.json'))
    require('PASS ROUTES' in read(folder/'live_end.log'), "Missing native preview pass")
    require(len(previews) == len({(ctx,i) for ctx,i,_ in previews}), 'Duplicate native command in context')
    preview_status = {(ctx,ident):result for ctx,ident,result in previews}
    inventory = json.loads(read(folder/'inventory.json'))['editors']
    for ctx, methods in [('MountTool_Editor-AttachPoint','BrowseAttachSkeleton'),
                         ('MountTool_Editor-AttachedMountChange','RefitSet SaveSlot'),
                         ('MountTool_Editor-AttachedRiders','ConvertRiderToAttached ConvertRiderToSynchronized '
                            'ConvertSetToAttached ConvertSetToSynchronized SaveConvertedAnimation')]:
        for method in methods.split():
            require(preview_status.get((ctx, 'panel/@'+method)) == 'previewed', f'Missing preview {ctx}/{method}')
    cases = {"host",*inventory}
    observed = {'host': 'AE'}
    for editor in inventory:
        observed[editor] = next(module for module,values in IDS.items() if editor in values.split())
    routes = [['上下文','命令名称','类型','调用 ID 或动态格式','模型类型','参数','需要交互授权','打开窗口类型','预览结果','宿主确认请求次数']]
    by_module = collections.defaultdict(list)
    for file in sorted(folder.glob('native-*.json')):
        key = file.stem.removeprefix('native-')
        editor = key.split('-')[0]
        if editor not in observed:
            continue
        require(file.stat().st_mtime_ns >= (folder/'real.pid').stat().st_mtime_ns, f'Stale inventory: {file}')
        cases.discard(key)
        records = json.loads(read(file))
        require(len({r['id'] for r in records}) == len(records), 'Ambiguous id in '+key)
        for row in records:
            kind, name, ident = row['kind'], row['name'], row['id']
            parameters = ', '.join(p['name'] + ('?' if p['optional'] else '') + ' ' + p['type']
                                   for p in row['parameters'])
            display = re.sub(r'^view/[0-9a-f]{32}/', 'view/{modelId}/',ident)
            display = re.sub(r'^timeline/[0-9a-f]{32}/','timeline/{timelineId}/',display)
            routes.append([key,name,kind,display,row.get('model'),parameters,row['requiresInteractive'],row.get('opensDialog'),
                           preview_status.get((key,ident),'contextDependent'),native.get(ident,0) if editor=='host' else ''])
            by_module[(observed[editor],name)].append((key,display))
    require(not cases, f'Missing editor catalogs: {cases}')
    require(len(previews)==sum(r[8]!='contextDependent' for r in routes[1:]),'Unmatched native preview IDs')
    output.mkdir(parents=True,exist_ok=True)
    table(output/'MCP-2.5-tools.csv',tools)
    with (output/'MCP-2.5-parameters.csv').open(encoding='utf-8-sig',newline='') as source:
        actual = {(ctx,key):(state,detail) for _,ctx,_,key,state,detail in list(csv.reader(source))[1:]}
    routes[0].extend(['专项执行状态','专项观察或限制'])
    for row in routes[1:]:
        row.extend(actual.get((row[0],row[3]),('','')))
    require(sum(bool(r[10]) for r in routes[1:])==len(actual),'Missing routes from parameter run')
    table(output/'MCP-2.5-native.csv',routes)
    table(output/'MCP-2.5-dispatch.csv',[['原生命令 ID 或动态格式','确认请求次数','其中窗口排队次数'],*[[k,n,queued[k]] for k,n in sorted(native.items())]])
    # A direct tool is evidence for a workflow, not a claim about the corresponding UI control.
    alternatives = {
        ('AssetEditor','OpenEditorCommand'): 'ae_open_editor · editorId',
        ('SharedCore','OpenEditorCommand'): 'ae_open_editor · editorId',
        ('SharedUI','OpenNodeInCommand'): 'ae_open_asset · packId / path / editorId',
        ('AssetEditor','InstallCommand'): 'ae_plugin_market · install',
        ('AssetEditor','InstallFromFileCommand'): 'ae_plugin_market · installZip',
        ('AssetEditor','UpdateCommand'): 'ae_plugin_market · update',
        ('AssetEditor','RemoveCommand'): 'ae_plugin_market · remove',
        ('Kitbashing','TakeScreenshotCommand'): 'ae_viewport_capture · tabId',
        ('Kitbashing','TransformCommand'): 'ae_kitbash_transform · tabId',
        ('Kitbashing','SelectionCommand'): 'ae_kitbash_selection · tabId',
    }
    decisions = [['来源','模块','源码标识','分类','可调用入口或限制']]
    exact = {
        'OpenProjectCommand':'ae_open_project · path',
        'OpenProjectFolderCommand':'ae_open_project · path',
        'CreateNewProjectCommand':'ae_project_action · create',
        'ImportPackAsAsProjectCommand':'ae_project_action · importPack',
        'ImportPackAsProjectCommand':'ae_project_action · importPack',
        'ImportReferencePackCommand':'ae_project_action · reference',
        'OpenPackForEditingCommand':'ae_project_action · openPack',
        'OpenGamePackCommand':'ae_project_action · openGame',
        'OpenGamePacksCommand':'ae_project_action · openGame',
        'ClearRecentPackFilesCommand':'ae_project_action · clearRecent',
        'CreateNewPackCommand':'ae_create_pack',
        'RenameNodeCommand':'ae_pack_action · rename / renameFolder',
        'DeleteNodeCommand':'ae_pack_action · remove / removeFolder',
        'ReloadPackFromDiskCommand':'ae_pack_action · reload',
        'ChangeOutputLocationCommand':'ae_project_action · configure',
        'GenerateFromBattleSetCommand':'ae_native_call · campaign/generate',
        'FreezeRootBoneCommand':'ae_native_call · campaign/freeze',
        'ClosePackContainerFileCommand':'ae_pack_action · unload',
        **{name:'ae_native_call · main/'+name+' · parameter = {tabId}'
            for name in ['CloseToolCommand','CloseOtherToolsCommand','CloseAllToolsCommand',
                         'CloseToolsToLeftCommand','CloseToolsToRightCommand']},
    }
    # Supplemental controls have their own session-scoped catalog and execution log.
    controls = {}
    with (output/'MCP-2.5-controls.csv').open(encoding='utf-8-sig',newline='') as source:
        for module,name,route,status,detail in list(csv.reader(source))[1:]:
            kind='已实测控件' if status=='已执行' else '已接入外部入口'
            controls[module,name] = (kind, f'ae_native_call · {route}。{detail}')
    require(len(controls)==21,'Run check_parameter_run.py before generating the source map')
    with (ROOT/'MCP-2.3-commands.csv').open(encoding='utf-8-sig',newline='') as source:
        for origin,module,name,old,note in list(csv.reader(source))[1:]:
            hits = list(by_module.get((module,name),[]))
            if module in {'AssetEditor','SharedUI','Reports','BlenderControls','Audio','AnimationFragmentEditor','BmdEditor'}:
                hits += by_module.get(('AE',name),[])
            if module == 'Audio':
                hits += by_module.get(('AudioEditor',name),[])
            if module == 'AudioEditor':
                hits += [pair for pair in by_module.get(('AE',name),[]) if pair[0].startswith(('host-Audio','host-Dialogue','host-NewAudio'))]
            if module == 'SharedUI' and name=='HandleColourChangedCommand':
                hits += [pair for pair in by_module.get(('AE',name),[]) if pair[0]=='host-RenderSettingsWindow']
            if module=='Kitbashing':
                hits += [pair for pair in by_module.get(('AE',name),[]) if pair[0].startswith(('host-PhotoStudio',
                    'host-PinTool','host-VertexDebugger','host-SaveDialog','host-MeshFitter','host-ReRigging'))]
            if module=='ImportExport':
                hits += [pair for pair in by_module.get(('AE',name),[]) if pair[0].startswith(('host-Export','host-Import'))]
            if module == 'Shared':
                hits += by_module.get(('AE',name),[])
            if module in {'GameWorld','Shared','SharedCore','ImportExport'}:
                hits += [item for (owner,cmd),records in by_module.items() if owner!='AE' and cmd==name for item in records]
            if (module,name) in controls:
                kind,detail = controls[module,name]
            elif name in exact and module in {'AssetEditor','SharedUI','CampaignAnimationSetEditor'}:
                kind, detail = '已实测功能',exact[name]
            elif hits and origin!='事件':
                key,ident = hits[0]
                kind = '发现同名入口'
                if ident in queued and name in windows:
                    kind = '已实测窗口开关'
                ctx = key if key.startswith('host') or '-' not in key else key.split('-')[0] + ' · path /' + '/'.join(key.split('-')[1:])
                detail = f'ae_native_commands → ae_native_call · {ctx} · {ident}。按当前上下文刷新参数和 ID'
            elif module=='Kitbashing' and name in ('SetSelectionModeCommand','BaseImportReferenceCommand'):
                targets = ('FaceSelectionModeCommand','VertexSelectionModeCommand','ObjectSelectionModeCommand') if name=='SetSelectionModeCommand' else ('ImportGeneralReferenceCommand','ImportKarlHammerReferenceCommand')
                names = [c for c in targets if (module,c) in by_module]
                kind,detail = '抽象基类','基类不能单独实例化。已发现的具体命令见 ae_native_commands · '+'、'.join(names)
            elif module=='AudioEditor' and name=='Create':
                kind,detail = '工厂方法','IAudioProjectMutationUICommandFactory.Create 由 ae_native_call 的 audio/ 路由调用，需传入活动音频行'
            elif module=='SharedUI' and name=='OnHandleColourChangedCommand' and ('AE','HandleColourChangedCommand') in by_module:
                kind,detail = '生成的命令名','RelayCommand 生成名为 HandleColourChangedCommand，在 RenderSettingsWindow 中发现并预览'
            elif module=='AssetEditor' and name=='OpenWebpageCommand':
                kind,detail = '固定外链','ae_native_commands 搜索 MenuBar/Open…TutorialCommand。仅使用 AE 已定义的目标，未跳转外部程序'
            elif (module,name) in alternatives:
                kind,detail = '另有专用工具',alternatives[(module,name)] + '。仅对应业务操作，未验证原控件'
            elif origin=='插件' and module=='GitManager' and name not in ('NextCommand','PreviousCommand','SetupCommand','InstallCommand','ManageCommand'):
                kind,detail = '本地 Git 接口','ae_git_action · 已核对本地 41 项。弹窗行为不作等价承诺'
            elif origin=='事件':
                kind,detail = '界面事件',note
            elif module=='TwuiEditor':
                kind,detail = '未注册的编辑器',note
            elif module=='GitManager':
                kind,detail = '插件界面或安装向导',note
            elif name in {'Source','Command'}:
                kind,detail = '通用绑定名称',note
            elif module=='SharedUI' and name=='NewFileFromTemplateCommand':
                kind,detail = '依赖模板注册','ae_native_commands 查 template/。本次未枚举到已注册模板'
            elif old in {'部分对应','保留'}:
                kind,detail = '未证实直接入口','旧版映射供定位。'+note
            else:
                kind,detail = '原有映射待逐项验证',note
            decisions.append([origin,module,name,kind,detail])
    table(output/'MCP-2.5-commands.csv',decisions)
    for table_path in output.glob('MCP-2.5-*.csv'):
        data = read(table_path)
        require(not re.search(r'(?:view|dialog|timeline)/[0-9a-f]{32}/|[A-Za-z]:[\\/]',data),f'Local identifier in {table_path}')
    print(json.dumps(dict(archive=archive.name,sha256=hashlib.sha256(archive.read_bytes()).hexdigest(),
        pid=pid,editors=len(inventory),tools=len(calls),calls=sum(map(len,calls.values())),
        discovered_rows=len(routes)-1,preview_check=collections.Counter(x[2] for x in previews),confirmed_patterns=len(native),confirmed_requests=sum(native.values()),dialog_requests=sum(queued.values()),
        decisions=collections.Counter(row[3] for row in decisions[1:])),indent=2,ensure_ascii=False))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('archive',type=Path)
    parser.add_argument('--output',type=Path,required=True)
    args = parser.parse_args()
    check(args.folder, args.archive, args.output)
