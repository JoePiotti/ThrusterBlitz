import bpy
import numpy as np

SRC = r"C:\Users\joepi\Downloads\pistol scifi 2 parts.glb"
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
for obj in bpy.data.objects:
    if obj.type != "MESH":
        print("OTHER", obj.type, obj.name, "parent", obj.parent.name if obj.parent else "-")
        continue
    mesh = obj.data
    mesh.calc_loop_triangles()
    world = np.array([tuple(obj.matrix_world @ v.co) for v in mesh.vertices])
    mats = []
    for mat in mesh.materials:
        tex = None
        if mat and mat.use_nodes:
            for node in mat.node_tree.nodes:
                if node.type == "TEX_IMAGE" and node.image:
                    tex = node.image.name + " " + str(tuple(node.image.size))
        mats.append((mat.name if mat else "none", tex))
    print("MESH", obj.name, "tris", len(mesh.loop_triangles), "uv", len(mesh.uv_layers))
    print("  lo", np.round(world.min(0), 3), "hi", np.round(world.max(0), 3), "mats", mats)
print("IMAGES")
for img in bpy.data.images:
    print(img.name, tuple(img.size))
