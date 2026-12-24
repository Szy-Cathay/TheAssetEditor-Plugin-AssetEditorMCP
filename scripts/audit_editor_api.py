"""Extract the built-in editor bindings and commands from the checked-out AE source."""
import csv
import json
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
AE = ROOT / 'TheAssetEditor'
OUTPUT = ROOT / 'Editors.AssetEditorMCP' / 'EditorBindings.json'
NATIVE = ROOT / 'Editors.AssetEditorMCP' / 'NativeBindings.json'
IDS = {
    'AnimationFragmentEditor': 'AnimationPack_Editor AnimationBatchExporter_Editor',
    'AnimationReTarget': 'AnimationRetarget_Editor', 'AudioEditor': 'Audio_Editor',
    'AudioExplorer': 'AudioExplorer_Editor', 'BmdEditor': 'BMD_Editor',
    'CampaignAnimationSetEditor': 'XML_CampaginBin_Edtior', 'CscEditor': 'Csc_Editor',
    'KeyframeEditor': 'AnimationKeyFrame_Editor', 'Kitbashing': 'Kitbash_Editor',
    'MetaDataEditor': 'Meta_Editor SuperView_Editor', 'MusicDatEditor': 'MusicDat_Editor',
    'MusicProjectEditor': 'MusicProject_Editor', 'RiderAnimationEditor': 'MountTool_Editor',
    'SkeletonEditor': 'VisualSkeletonEditor', 'TextureEditor': 'Texture_Editor',
    'TwuiEditor': 'Twui_Editor', 'VfxEditor': 'Vfx_Editor',
    'Shared': 'XML_Editor XML_VariantMesh_Editor XML_Anim_Editor XML_InvBoneEditor'
}
INPUTS = {'IsChecked','SelectedItem','SelectedValue','SelectedIndex','Value','IsSelected','IsExpanded',
          'Text','IsOn','SelectedColor','SelectedDate','SelectedObject','SelectedValuePath','Color'}
def scan(locations=None, methods=None):
    result = {}
    files = subprocess.check_output(['git','-C',AE,'ls-files','-z','Editors','AssetEditor','AssetEditor.Hosting',
                                     'AssetEditorUpdater','Shared','GameWorld'])
    for file in files.decode().split('\0'):
        if not file.endswith(('.cs','.xaml')) or 'Test' in file:
            continue
        path = Path(file)
        # Keep host-wide infrastructure distinct from Editors/Shared. A shared dialog
        # binding is not permission to mutate a like-named property on any editor.
        module = path.parts[1] if path.parts[0] in ('Editors','Shared') else path.parts[0]
        s = (AE/path).read_text(encoding='utf-8-sig', errors='replace')
        out = result.setdefault(module,{'names':set(),'inputs':set(),'commands':set(),'handlers':set()})
        if locations is not None:
            locations[file] = module
        if file.endswith('.cs'):
            out['commands'].update(re.findall(r'\bclass\s+(\w+Command)\b',s))
            out['commands'].update(x.removesuffix('Async')+'Command' for x in re.findall(
                r'\[RelayCommand[^]]*\]\s+(?:(?:public|private|async|partial|static|internal|protected)\s+)*(?:void|Task|bool)\s+(\w+)',s))
            out['commands'].update(re.findall(r'public\s+(?:I\w*Command|RelayCommand)(?:<[^>]*>)?\??\s+(\w+)',s))
            continue
        s = re.sub(r'<!--.*?-->', '', s, flags=re.S)
        if methods is not None:
            methods.setdefault(module,set()).update(re.findall(r'\bMethodBinding\s+(\w+)',s))
        for match in re.finditer(r'([\w.]+)\s*=\s*"\{(?:[a-zA-Z]+:)?(?:Binding|MethodBinding)\s+(?:Path\s*=\s*)?([\w.]+)([^"]*)"', s):
            prop, name, args = match.groups()
            fields = [x for x in name.split('.') if x and x[0].isupper() and x!='DataContext']
            if not fields:
                continue
            if prop.endswith('Command') or 'MethodBinding' in match[0] or fields[-1].endswith('Command'):
                out['commands'].add(fields.pop())
            elif (prop in INPUTS or 'TwoWay' in args) and not re.search(r'Mode\s*=\s*OneWay\b',args):
                out['inputs'].add(fields[-1])
            out['names'].update(fields)
        for event in re.finditer(r'\b(?:Click|Checked|Unchecked|SelectionChanged|ValueChanged|TextChanged|Drop|MouseDoubleClick|KeyDown)="(\w+)"',s):
            out['handlers'].add(event[1])
    return {k:{name:sorted(values) for name,values in v.items()} for k,v in sorted(result.items())}

def generate(catalog):
    common = ['DisplayName','StatusText','Status','HasUnsavedChanges','CanUndo','CanRedo','Name','Description',
              'Items','Children','PossibleValues','SelectedItem','Value','Label','Header','IsSelected','IsExpanded',
              'SceneObjects','Player','MeshName','AnimationName','IsVisible','IsPlaying','CurrentFrame','FrameCount',
              'ShowMesh','ShowSkeleton','ShowWireFrame','ShowBoundingBox','ShowBoneNames','BoneScale','ShowGrid',
              'IsLoaded','HasSelection','SelectedBone','SelectedNode','SelectedElement','SelectedComponent','SelectedCurveSeries',
              'RootElements','AllElements','Tree','Rows','Curve','Channels','Keys','Text','Title','Kind','Key','Id',
              'SelectedChannel','SelectedKey','ViewModel','Filter','SelectedProperty','SelectedObject','CanRemove',
              'MetaEditor','PersistentMetaEditor','SelectedTag','SelectedAttribute','Time','StartTime','EndTime',
              'SceneExplorer','SceneNodeEditor','MenuBar','TransformTool','SelectedMesh','ToggleSelected','Animation']
    bindings = {}
    for module,ids in IDS.items():
        mods = [module, 'Shared']
        if module in ('AudioEditor','AudioExplorer','MusicProjectEditor'): mods.append('Audio')
        for editor in ids.split():
            names=set(common)
            inputs=set('SelectedItem SelectedElement SelectedNode SelectedComponent SelectedKey SelectedChannel SelectedCurveSeries SelectedTag IsSelected IsExpanded ShowMesh ShowSkeleton ShowBoneNames ShowGrid'.split())
            for key in mods:
                names.update(catalog[key]['names'])
                inputs.update(catalog[key]['inputs'])
            if editor.startswith('XML_') and editor!='XML_CampaginBin_Edtior': inputs.add('Text')
            if editor=='BMD_Editor': names.update('Props VfxInfos PolyMeshes TerrainHoles Sounds LightProbes PointLights SpotLights CscInfos'.split())
            if editor=='Vfx_Editor': inputs.update('NewEmitterId NewEmitterType NewReferenceTarget NewOverrideName NewFragment NewPropertyName'.split())
            bindings[editor]={'names':sorted(names|inputs),'inputs':sorted(inputs)}
    return json.dumps(bindings,ensure_ascii=False,sort_keys=True,indent=1)+'\n'

def check_map(catalog, path):
    """Require a recorded decision for every current host command and event."""
    expected = {(label, module, name) for module, values in catalog.items()
                for label, key in (('AE','commands'), ('事件','handlers')) for name in values[key]}
    with path.open(encoding='utf-8-sig', newline='') as f:
        rows = list(csv.reader(f))[1:]
    if any(len(row) != 5 or not all(row) for row in rows):
        raise SystemExit('Expected five nonempty columns in the decision table')
    actual = {tuple(row[:3]) for row in rows if row[0] != '插件'}
    if len({tuple(row[:3]) for row in rows}) != len(rows):
        raise SystemExit('Duplicate decisions in the command map')
    if expected != actual:
        raise SystemExit(f'Unmapped: {sorted(expected-actual)}. Obsolete: {sorted(actual-expected)}')
    registered = set(re.findall(r'"(ae_\w+)"',(ROOT/'Editors.AssetEditorMCP/Capabilities.cs').read_text(encoding='utf-8-sig')))
    unknown = {t for row in rows for t in re.findall(r'ae_[a-z0-9_]+',row[-1])} - registered
    if unknown:
        raise SystemExit(f'Unknown tools in the decision table: {sorted(unknown)}')
    print(len(actual),'host command/event decisions checked,',len(rows)-len(actual),'peer rows')

if __name__=='__main__':
    import argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--update',action='store_true')
    parser.add_argument('--inventory',type=Path)
    parser.add_argument('--check-map',type=Path,help='Check host coverage and referenced tool names in a decision CSV')
    args=parser.parse_args()
    parser_files = {}
    methods={}
    result=scan(parser_files,methods)
    scoped = {editor:sorted(methods.get(module,set()) | methods.get("Shared",set()))
              for module,editors in IDS.items() for editor in editors.split()}
    native = json.dumps(scoped,ensure_ascii=False,sort_keys=True,indent=1)+'\n'
    if args.update: NATIVE.write_text(native,encoding="utf-8",newline="\n")
    if NATIVE.read_text(encoding="utf-8") != native: raise SystemExit('Review changed AE MethodBinding targets.')
    print(len(set().union(*methods.values())),'XAML method names checked')
    if args.check_map: check_map(result, args.check_map)
    text=generate(result)
    if args.update: OUTPUT.write_text(text,encoding='utf-8',newline='\n')
    if args.inventory: args.inventory.write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    if OUTPUT.read_text(encoding='utf-8')!=text: raise SystemExit('AE bindings changed. Review before updating.')
    print(len(parser_files),'source files,',len(json.loads(text)),'editors,',sum(len(x['commands']) for x in result.values()),'command names by module')
