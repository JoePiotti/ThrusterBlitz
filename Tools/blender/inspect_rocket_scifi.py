import bpy
import numpy as np
from mathutils import Vector

SRC = r"C:\Users\joepi\Downloads\rocket launcher scifi 3 parts.glb"

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)

print("OBJECTS", len(bpy.data.objects))
for obj in bpy.data.objects:
    kind = obj.type
    parent = obj.parent.name if obj.parent else "-"
    extra = ""
    if obj.type == "MESH":
        mesh = obj.data
        mesh.calc_loop_triangles()
        tris = len(mesh.loop_triangles)
        world = np.array([tuple(obj.matrix_world @ v.co) for v in mesh.vertices])
        lo = world.min(0)
        hi = world.max(0)
        mats = []
        for mat in mesh.materials:
            tex = None
            if mat and mat.use_nodes:
                for node in mat.node_tree.nodes:
                    if node.type == "TEX_IMAGE" and node.image:
                        tex = node.image.name + " " + str(node.image.size[:])
            mats.append((mat.name if mat else "none", tex))
        extra = f" tris={tris} verts={len(mesh.vertices)} uv={len(mesh.uv_layers)} lo={np.round(lo,3)} hi={np.round(hi,3)} mats={mats}"
    print(f"{kind} {obj.name} parent={parent}{extra}")

print("IMAGES")
for img in bpy.data.images:
    print(img.name, img.size[:], img.filepath)
