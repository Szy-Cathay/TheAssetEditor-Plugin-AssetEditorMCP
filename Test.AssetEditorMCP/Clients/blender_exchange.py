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
assert len(objects) == 1 and objects[0].data.uv_layers
mesh = objects[0]
triangles = len(mesh.data.loop_triangles)
assert triangles > 0
mesh.location.x += 0.125
bpy.context.view_layer.update()
if bpy.ops.export_scene.gltf(filepath=str(destination), export_format="GLB", export_animations=False,
                             export_skins=False, export_materials="NONE", export_tangents=True) != {"FINISHED"}:
    raise RuntimeError("GLB export failed")
print("Blender", bpy.app.version_string, "static GLB export", triangles, "triangles, translated 0.125 along X")
