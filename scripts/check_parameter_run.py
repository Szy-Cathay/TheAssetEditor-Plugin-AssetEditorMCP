"""Reconcile the parameter and control matrix against confirmed stdio calls and fixture observations."""
import argparse
import ast
import collections
import csv
import json
import re
import zipfile
from pathlib import Path

from check_native_run import read, require, table


def normalize(key):
    def replace(match):
        prefix = match[1]
        token = dict(view="modelId", timeline="timelineId", plugin="itemId", storage="itemId")[prefix]
        return prefix + "/{" + token + "}/"
    return re.sub(r'(view|timeline|plugin|storage)/[0-9a-f]{32}/',replace,key)


def rows(path):
    with path.open(encoding="utf-8-sig",newline="") as source:
        return list(csv.reader(source))[1:]


def check(folder,archive,baseline,output):
    # Retain the original cohort even if a later build can preview more signatures.
    with zipfile.ZipFile(archive) as z:
        version=json.loads(z.read("plugin.json").decode("utf-8-sig"))["version"]
        for name in z.namelist():
            require(z.read(name)==(folder/"installed/asset-editor-mcp"/name).read_bytes(),name)
    groups="controllers scenes bones mesh execute soundrows controls21 settings21 tree6 treewindows advanced seed commands services"
    pids=set()
    confirmed=collections.Counter()
    seen=set()
    for group in groups.split():
        path=folder/("live_"+group+".jsonl")
        header,*calls=map(json.loads,read(path).splitlines())
        log=read(path.with_suffix(".log"))
        require(header["version"]==version and "Traceback" not in log and "PASS" in log,group)
        require(path.stat().st_mtime_ns>=archive.stat().st_mtime_ns,"Old run: "+group)
        if group not in ("commands","services"):
            pids.add(header["pid"])
        for c in calls:
            if c.get("native") and c["confirm"]:
                confirmed[c["native"]]+=1
    require("PASS CAMPAIGN" in read(folder/"live_services.log"),"Campaign outputs")
    require("VERIFIED TEST REMOVAL CANCELLED" in read(folder/"live_settings21.log"),"Settings cancellation")
    require("VERIFIED EMPTY STORAGE" in read(folder/"live_settings21.log"),"Empty store")
    require(confirmed["dialog/submit"]>=5 and confirmed["history/undo"]>=11,"Missing follow-up actions")
    settings_log=read(folder/"live_settings21.log")
    require("BROWSER 5" in settings_log.splitlines(),"Unexpected market response")
    controls_log=read(folder/"live_controls21.log").splitlines()
    require("CANCEL RanToCompletion 4 4" in controls_log and "FILES 4" in controls_log,"Import and copy effects")
    require("WINDOW PinToolWindow [] [0] 0" in controls_log,"Missing pinned vertex")
    audio=[ast.literal_eval(line[6:]) for line in read(folder/"live_soundrows.log").splitlines() if line.startswith("STATE ")]
    require([a["states"] for a in audio[:5]]==[1,0,1,0,0],"State edits")
    require([a["events"] for a in audio[5:8]]==[0,1,0] and audio[5]["files"]==1,"Action edits")
    require([a["paths"] for a in audio[8:]]==[[1,0,0],[1,1,0],[1,1,1],[0,1,1]],"Dialogue edits")
    checks={}
    settings=set()
    for pid in pids:
        proof=folder/f"evidence-{pid}.jsonl"
        require(proof.stat().st_mtime_ns>=archive.stat().st_mtime_ns,"Stale evidence")
        for event in map(json.loads,read(proof).splitlines()):
            require(str(event["pid"])==str(pid),"Invalid evidence PID")
            if event["result"]!="executed":
                continue
            key=event["id"]
            require(confirmed[key]>0,"Missing confirmed MCP response for "+key)
            checks[event["context"],normalize(key)]=event["check"]
        path=folder/f"modal-{pid}-SettingsWindow.json"
        if path.is_file():
            settings.update(normalize(item["id"]) for item in json.loads(read(path)))
    # The cold-start suite checks the two generated assets and the recorder file hash.
    for key in ["campaign/fragments","campaign/freeze","campaign/generate","MenuBar/TouchedFileRecorderExtractCommand"]:
        require(confirmed[key]>0,key)
        checks["host",key]="已检查返回数据或生成文件"
    blocked={
        "CopyNodePathCommand":"会改写系统剪贴板",
        "OpenNodeInHxDCommand":"会启动外部 HxD",
        "OpenNodeInNotepadCommand":"会启动外部文本编辑器",
        "OpenPackInFileExplorerCommand":"会启动系统资源管理器",
        "RmvToTextCommand":"生成后会调用系统资源管理器定位报告",
        "ExportCAVp8AsWebMCommand":"原生 WebM 需要电影事件和匹配的 WEM，单帧无声测试文件没有配套音频"
    }
    parameters=[["原测试分组","上下文","名称","命令 ID","执行状态","实测观察或限制"]]
    counts=collections.Counter()
    for context,name,kind,key,*other in rows(baseline/"MCP-2.5-native.csv"):
        bucket="tree" if kind=="tree" else other[4]
        if bucket not in {"tree","requiresInput","typedPreview"}:
            continue
        note=checks.get((context,key))
        if note is None:
            require(bucket=="tree" and name in blocked,"Missing execution: "+context+" "+key)
            state="未执行"
            note=blocked[name]
        else:
            counts[bucket]+=1
            state="已执行"
            if note.startswith("window opened: "):
                state="已打开窗口"
                note=note.replace("window opened: ","")
            if name in {"CreateEmptyWarhammer3AnimSetFileCommand","RenameSelectedFileCommand","NewEntryCommand"}:
                state="已提交窗口"
                note+="，提交后核对列表项数"
            if name in {"AdvancedImportCommand","AdvancedExportCommand"}:
                state="已打开窗口"
                note="隔离窗口已取消，未执行文件转换"
            if name=="DisplayImportFileToolCommand":
                note="传入交换目录 GLB，直接初始化 AE 导入向导，另测启动和取消"
            if name=="TransformBoneCommand":
                note+="，未模拟手柄拖动"
            if name=="TransformVertexCommand":
                note="AE 撤销栈已记录单位变换，未拖动手柄"
            note=note.replace("returned","命令正常返回").replace("recorded by AE","AE 已记入撤销栈")
            note=note.replace("AE history; CSC cleared non-element object selection","已入栈，CSC 自动清除非场景元素的对象选择")
            note=note.replace("AE history + undo ","已撤销，撤销前后帧数 ").replace("AE history + ","已入栈，模式和选中数 ").replace("verified order","已核对排序结果")
            if context=="Audio_Editor" and key!="editor/reload":
                note="已核对项目中的文件、状态、事件或对话路径数量"
        parameters.append([bucket,context,name,key,state,note])
    require(counts=={"tree":24,"requiresInput":75,"typedPreview":159} and len(parameters)==265,str(counts))
    baseline_keys={(r[1],r[3]) for r in parameters[1:]}
    additions={"selection/open":("OpenSelectionList","已打开窗口","全选和取消全选均回读结果"),
               "scene/inspect":("InspectSceneNode","已执行","切换网格面板和主节点面板"),
               "timeline/{timelineId}/click":("ItemClickCommand","已执行","传入当前时间轴项目执行选择命令")}
    for context,raw,bucket in json.loads(read(folder/"previews.json")):
        key=normalize(raw)
        if bucket not in {"typedPreview","requiresInput"} or (context,key) in baseline_keys:
            continue
        require((context,key) in checks and key in additions,"Unverified new parameter route: "+key)
        parameters.append(["新增 "+bucket,context,additions[key][0],key,*additions[key][1:]])
        counts[bucket]+=1
    require(len(parameters)==268,"Current parameter cohort changed")
    output.mkdir(exist_ok=True,parents=True)
    table(output/"MCP-2.5-parameters.csv",parameters)
    # Map each missing source binding to an actual runtime ID. Do not infer execution from discovery.
    controls=[["模块","名称","入口","执行状态","实测观察或限制"]]
    special={
        "ItemClickCommand":("Csc_Editor","timeline/{timelineId}/click","已执行带时间轴项目 ID 的点击命令"),
        "SkipVersionCommand":("host","view/{modelId}/SkipVersionCommand","测试候选版本，个人设置禁写"),
        "CopyScaleToChildren":("host","view/{modelId}/@CopyScaleToChildren","已选骨骼，未逐个验证子骨骼缩放"),
        "ResetOffsetTransforms":("host","view/{modelId}/@ResetOffsetTransforms","已选骨骼，命令返回"),
        "CancelImportCommand":("host","view/{modelId}/CancelImportCommand","已启动导入，取消前后目标包均为 4 个文件"),
        "CopyTexturesToOutputPack":("Kitbash_Editor","mainNode/@CopyTexturesToOutputPack","临时包载入 4 个文件"),
        "ResetAttachmentPointListCommand":("Kitbash_Editor","mainNode/ResetAttachmentPointListCommand","主节点执行返回，未逐个核对挂点"),
        "CopyPivotToAllMeshesCommand":("Kitbash_Editor","mesh/CopyPivotToAllMeshesCommand","几何面板执行返回，未逐个核对枢轴"),
    }
    notes={"CancelCommand":"已取消隔离插件移除计划","RemoveSelectedCommand":"隔离 Better UI 副本进入待移除列表",
        "ClearCommand":"空测试目录清理回调已运行","RefreshCommand":"刷新后回读 5 项",
        "OpenRepoCommand":"传入市场条目生成计划，未启动浏览器","OpenCommand":"未打开系统目录",
        "OpenFolderCommand":"未启动资源管理器","OpenHelpPageCommand":"未启动外部帮助程序",
        "SetSelectionCommand":"回读顶点 0","AddFromSelectionCommand":"源网格数变为 1","ClearSourceMeshesCommand":"源网格数变为 0",
        "SelectAll":"2 项均选中","DeselectAll":"选中数为 0"}
    for _,module,name,status,_ in rows(baseline/"MCP-2.5-commands.csv"):
        if status!="未证实直接入口":
            continue
        if name in special:
            context,key,note=special[name]
        else:
            context="host"
            candidates=settings if module=="AssetEditor" else {k for ctx,k in checks if ctx==context}
            options=[k for k in candidates if k.endswith("/"+name)]
            require(len(options)==1,name)
            key=options[0]
            note=notes[name]
        ran=(context,key) in checks
        require(ran or name in {"OpenRepoCommand","OpenCommand","OpenFolderCommand","OpenHelpPageCommand"},key)
        controls.append([module,name,key,"已执行" if ran else "已发现，未启动外部程序",note])
    require(len(controls)==22 and sum(c[3]=="已执行" for c in controls)==17,"Control coverage")
    table(output/"MCP-2.5-controls.csv",controls)
    print(dict(counts), "controls 17 executed + 4 external", "fixture processes",sorted(pids))


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder",type=Path)
    parser.add_argument("archive",type=Path)
    parser.add_argument("baseline",type=Path)
    parser.add_argument("--output",type=Path,required=True)
    check(**vars(parser.parse_args()))
