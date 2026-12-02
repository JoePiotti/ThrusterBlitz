"""Print bounds, materials, and triangle count for the new SMG."""
import bpy
import numpy as np
from mathutils import Matrix

src = r"C:\Users\joepi\Downloads\smg new.glb"
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)

for obj in bpy.data.objects:
    print("OBJ", obj.type, obj.name, "parent", obj.parent.name if obj.parent else None)
    if obj.type != "MESH":
        continue
    mesh = obj.data
    mesh.transform(obj.matrix_world)
    obj.matrix_world = Matrix.Identity(4)
    mesh.update()
    mesh.calc_loop_triangles()
    world = np.array([tuple(v.co) for v in mesh.vertices])
    print("TRIS", len(mesh.loop_triangles), "VERTS", len(mesh.vertices), "LOOPS", len(mesh.loops))
    print("DIM", [round(float(v), 4) for v in obj.dimensions])
    print("MIN", [round(float(v), 4) for v in world.min(0)])
    print("MAX", [round(float(v), 4) for v in world.max(0)])
    print("MEAN", [round(float(v), 4) for v in world.mean(0)])
    for axis, name in enumerate("XYZ"):
        col = world[:, axis]
        span = float(col.max() - col.min())
        low = col <= col.min() + span * 0.08
        high = col >= col.max() - span * 0.08
        print(
            name,
            "span", round(span, 4),
            "low_spread", [round(float(v), 4) for v in world[low].std(0)],
            "high_spread", [round(float(v), 4) for v in world[high].std(0)],
            "nlow", int(low.sum()),
            "nhigh", int(high.sum()),
        )
    print("MATERIALS")
    for mat in mesh.materials:
        if mat is None:
            print("  None")
            continue
        images = []
        if mat.use_nodes:
            for node in mat.node_tree.nodes:
                if node.type == "TEX_IMAGE" and node.image:
                    images.append((node.image.name, node.image.size[:], node.image.colorspace_settings.name))
        print(" ", mat.name, images)
    print("UV", len(mesh.uv_layers), [layer.name for layer in mesh.uv_layers])
