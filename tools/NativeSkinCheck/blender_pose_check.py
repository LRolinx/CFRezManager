"""Run in background Blender with -- <export.obj> [more exports]."""
import json
from pathlib import Path
import runpy
import sys

import bpy
from mathutils import Matrix, Quaternion, Vector


def check(path, require_textures):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    plugin["import_selection"](path, new_scene=True)
    scene = bpy.context.scene
    rigs = [obj for obj in scene.objects if obj.type == 'ARMATURE']
    assert len(rigs) == 1, "Supply one model with its optional linked motion library"
    rig = rigs[0]
    if require_textures:
        assert not rig.get("ltb_unlinked"), rig.get("ltb_unlinked")
        for obj in scene.objects:
            if obj.type != 'MESH':
                continue
            assert obj.find_armature() == rig and all(v.groups for v in obj.data.vertices), obj.name
            assert obj.data.uv_layers.active and obj.active_material, obj.name
            nodes = obj.active_material.node_tree
            image = nodes.nodes.active
            assert image.type == "TEX_IMAGE" and image.image and image.image.packed_file, obj.name
            assert any(link.from_node == image and link.to_socket.identifier == "Base Color"
                       for link in nodes.links), obj.name
    meshes = []
    actions = list(bpy.data.actions)
    assert actions
    samples = {0, len(actions)//2, len(actions)-1} if len(actions) > 100 else set(range(len(actions)))
    max_error = count = 0
    with path.with_suffix(".rig.jsonl").open(encoding="utf-8") as stream:
        for line in stream:
            item = json.loads(line)
            if item.get("type") == "rig":
                bones = item["bones"]
                assert len(rig.data.bones) == len(bones)
                assert not item["error"], item["error"]
            elif item.get("type") == "mesh":
                meshes.append(item)
            elif item.get("type") == "clip":
                count += 1
                if count - 1 not in samples:
                    continue
                action = next(a for a in actions if a["ltb_clip"] == item["name"])
                assert action.use_fake_user and action["ltb_duration_ms"] == item["times"][-1]
                rig.animation_data.action = action
                if bpy.app.version >= (4, 4, 0):
                    rig.animation_data.action_slot = action.slots[0]
                for key in {0, len(item["times"])//2, len(item["times"])-1}:
                    t = 1 + item["times"][key] * scene.render.fps / (scene.render.fps_base * 1000)
                    scene.frame_set(int(t), subframe=t-int(t))
                    transforms = {}

                    def transform(index):
                        if index not in transforms:
                            values = item["frames"][key][index]
                            local = Quaternion(values[3:]).to_matrix().to_4x4()
                            local.translation = Vector(values[:3])
                            parent = bones[index]["ParentIndex"]
                            transforms[index] = local if parent < 0 else transform(parent) @ local
                        return transforms[index]

                    skin = []
                    for index, bone in enumerate(bones):
                        m = bone["GlobalBindMatrix"]
                        bind = Matrix([m[i:i+4] for i in range(0, 16, 4)])
                        skin.append(transform(index) @ bind.inverted())
                    for mesh in meshes:
                        obj = bpy.data.objects[mesh["name"]].evaluated_get(bpy.context.evaluated_depsgraph_get())
                        assert obj.vertex_groups and obj.modifiers["LTB"].object.original == rig
                        for i, influences in enumerate(mesh["weights"]):
                            if not influences:
                                continue
                            vertex = Vector(mesh["vertices"][i])
                            expected = sum(((skin[n] @ vertex)*w for n, w in influences), Vector((0, 0, 0)))
                            max_error = max(max_error, (expected - obj.data.vertices[i].co).length)
    print(path.name, len(bones), "bones", count, "actions", len(samples), "sampled, max error", max_error)
    assert meshes and count == len(actions) and max_error < 0.01


if not bpy.app.background:
    raise RuntimeError("Run in a separate background process")
plugin = runpy.run_path(str(Path(__file__).resolve().parents[2] / "Blender" / "cf_rez_import.py"))
args = sys.argv[sys.argv.index("--")+1:]
for filename in args:
    if filename != "--require-textures":
        check(Path(filename).resolve(), "--require-textures" in args)
