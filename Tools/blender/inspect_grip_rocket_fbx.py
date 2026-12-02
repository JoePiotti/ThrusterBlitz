import bpy
import numpy as np

FBX = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\GripRocket.fbx"

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=FBX)

for obj in bpy.data.objects:
    if obj.type != "MESH":
        parent = obj.parent.name if obj.parent else "-"
        loc = tuple(round(v, 3) for v in obj.matrix_world.translation)
        print(f"EMPTY {obj.name} parent={parent} loc={loc}")
        continue
    mesh = obj.data
    mesh.calc_loop_triangles()
    world = np.array([tuple(obj.matrix_world @ v.co) for v in mesh.vertices])
    lo = np.round(world.min(0), 3)
    hi = np.round(world.max(0), 3)
    center = np.round(world.mean(0), 3)
    parent = obj.parent.name if obj.parent else "-"
    print(f"MESH {obj.name} parent={parent} tris={len(mesh.loop_triangles)} center={center} lo={lo} hi={hi}")
