"""Save the new SMG's real textures. Do not read image.pixels; that buffer is empty."""
import os

import bpy

src = r"C:\Users\joepi\Downloads\smg new.glb"
out = r"C:\Users\joepi\Repos\HD2\Tools\blender\smg_preview"
os.makedirs(out, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)

for image in bpy.data.images:
    print("IMAGE", image.name, image.size[:], "packed", image.packed_file is not None, "source", image.source)
    path = os.path.join(out, image.name.replace(" ", "_") + ".png")
    image.filepath_raw = path
    image.file_format = "PNG"
    image.save()
    print("SAVED", path, os.path.getsize(path))

for mat in bpy.data.materials:
    if not mat.use_nodes:
        continue
    print("MAT", mat.name)
    for node in mat.node_tree.nodes:
        extra = ""
        if node.type == "TEX_IMAGE" and node.image:
            extra = node.image.name
        elif hasattr(node, "inputs"):
            vals = []
            for sock in node.inputs:
                if hasattr(sock, "default_value") and not hasattr(sock.default_value, "__len__"):
                    vals.append(str(round(float(sock.default_value), 3)))
            extra = " ".join(vals[:4])
        print(" ", node.type, node.name, extra)
