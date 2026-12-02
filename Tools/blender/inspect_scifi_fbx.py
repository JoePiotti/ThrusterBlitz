import bpy

FBX = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\ScifiRocket.fbx"
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=FBX)
for obj in bpy.data.objects:
    if obj.type != "MESH":
        print("OTHER", obj.name)
        continue
    xs = [v.co.x for v in obj.data.vertices]
    print(obj.name, "X", round(min(xs), 3), round(max(xs), 3), "parent", obj.parent.name if obj.parent else "-")
