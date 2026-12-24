"""Run in a fresh, offline Blender background process. Only handle the isolated fixture."""
import pathlib
import sys

import bpy

source, destination = (pathlib.Path(s).resolve() for s in sys.argv[sys.argv.index("--") + 1:])
if source.parent != destination.parent or destination.exists() or source.suffix != ".glb" or destination.suffix != ".glb":
    raise ValueError("Expected a fixture and an unused GLB in one exchange directory")

bpy.ops.wm.read_factory_settings(use_empty=True)
if bpy.ops.import_scene.gltf(filepath=str(source)) != {"FINISHED"}:
    raise RuntimeError("GLB import failed")
objects = [o for o in bpy.context.scene.objects if o.type == "MESH"]
rigs = [o for o in bpy.context.scene.objects if o.type == "ARMATURE"]
assert rigs and objects and len(bpy.data.actions) > 0
print("Rig meshes", [(o.name,len(o.vertex_groups),len(o.material_slots),len(o.data.polygons)) for o in objects])
objects = [o for o in objects if o.data.polygons and o.find_armature()]
assert len(objects) == 2
assert all(len(o.vertex_groups) > 0 and len(o.material_slots) > 0 for o in objects)
assert any(v.groups for o in objects for v in o.data.vertices)
print("Images", [(image.name,tuple(image.size)) for image in bpy.data.images])
assert any(image.size[0] > 0 and image.pixels[0] >= 0 for image in bpy.data.images)
bpy.ops.object.select_all(action="DESELECT")
for o in bpy.context.scene.objects:
    if o.type != "MESH" or o in objects:
        o.select_set(True)
if bpy.ops.export_scene.gltf(filepath=str(destination), export_format="GLB", export_animations=True, use_selection=True,
                             export_skins=True, export_materials="EXPORT", export_tangents=True) != {"FINISHED"}:
    raise RuntimeError("Rigged GLB export failed")
print("Blender", bpy.app.version_string, "rigged GLB export", len(objects), "meshes", len(rigs[0].data.bones), "bones", len(bpy.data.actions), "actions")
