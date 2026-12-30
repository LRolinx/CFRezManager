bl_info = {
    "name": "CF Rez Manager",
    "author": "CF Rez Manager",
    "version": (1, 2, 0),
    "blender": (4, 0, 0),
    "location": "File > Import > CF Rez Manager",
    "category": "Import-Export",
}

import json
import math
import os
from pathlib import Path
import sys
import uuid

import bpy
from mathutils import Matrix, Vector, Quaternion


def make_armature(data, header):
    arm = bpy.data.armatures.new(data["name"])
    rig = bpy.data.objects.new(data["name"], arm)
    rig["ltb_id"] = uuid.uuid4().hex
    rig["ltb_actions"] = 0
    bpy.context.collection.objects.link(rig)
    bpy.ops.object.select_all(action="DESELECT")
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    # Keep all bind and animation transforms in LTB space. Only the rig object
    # converts Y-up and applies the same fit transform as the OBJ importer.
    rig.matrix_world = (Matrix.Rotation(math.pi / 2, 4, 'X') @
                        Matrix.Scale(header["scale"], 4) @
                        Matrix.Translation(-Vector(header["center"])))
    rig.show_in_front = True
    arm.display_type = 'STICK'
    bpy.ops.object.mode_set(mode='EDIT')
    names = []
    try:
        for node in data["bones"]:
            bone = arm.edit_bones.new(node["Name"] or f"Node{node['Index']}")
            names.append(bone.name)
            m = node["GlobalBindMatrix"]
            bone.tail = (0, 1, 0)
            bone.matrix = Matrix([m[i:i+4] for i in range(0, 16, 4)])
            bone.length = max(0.001, 0.12 / header["scale"])
        for node, name in zip(data["bones"], names):
            if node["ParentIndex"] >= 0:
                arm.edit_bones[name].parent = arm.edit_bones[names[node["ParentIndex"]]]
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')
    for index, name in enumerate(names):
        arm.bones[name]["ltb_index"] = index
    if data["children"]:
        rig["ltb_children"] = json.dumps(data["children"], ensure_ascii=False)
        missing = [name for i, name in enumerate(data["children"], 1) if i not in data["linked"]]
        if missing:
            rig["ltb_unlinked"] = json.dumps(missing, ensure_ascii=False)
            print("CF Rez Manager: external clips not linked:", missing)
    if data["error"]:
        rig["ltb_animation_error"] = data["error"]
        print("CF Rez Manager:", data["error"])
    return rig, names


def bind_mesh(obj, data, rig, names):
    vertices, indices = data["vertices"], data["indices"]
    weights, uv = data["weights"], data["uv"]
    # One vertex can have different palette assignments in two draw calls.
    splits = {}
    for corner, influences in data["overrides"].items():
        corner = int(corner)
        original = indices[corner]
        key = (original, tuple(map(tuple, influences)))
        if key not in splits:
            splits[key] = len(vertices)
            vertices.append(vertices[original])
            weights.append(influences)
            if uv:
                uv.append(uv[original])
        indices[corner] = splits[key]
    mesh = obj.data
    mesh.clear_geometry()
    mesh.from_pydata(vertices, [], [indices[i:i+3] for i in range(0, len(indices), 3)])
    if uv:
        layer = mesh.uv_layers.new(name="UVMap")
        layer.data.foreach_set("uv", [v for i in indices for v in uv[i]])
    mesh.update()
    obj.name = mesh.name = data["name"]
    obj.parent = rig
    obj.matrix_basis = Matrix.Identity(4)
    groups = {}
    for index, influences in enumerate(weights):
        combined = {}
        for node, weight in influences:
            combined[node] = combined.get(node, 0.0) + weight
        for node, weight in combined.items():
            if weight < 0 or weight > 1.00001:
                obj["ltb_weights_clamped"] = True
            if weight <= 0:
                continue
            if node not in groups:
                groups[node] = obj.vertex_groups.new(name=names[node])
            groups[node].add([index], min(weight, 1.0), 'REPLACE')
    obj.modifiers.new("LTB", 'ARMATURE').object = rig


def add_clip(rig, names, clip):
    rig["ltb_actions"] += 1
    scene = bpy.context.scene
    fps = scene.render.fps / scene.render.fps_base
    times = [1 + t * fps / 1000 for t in clip["times"]]
    action = bpy.data.actions.new(clip["name"] or "LTB")
    action.use_fake_user = True
    action["ltb_model"] = rig.name
    action["ltb_id"] = rig["ltb_id"]
    action["ltb_clip"] = clip["name"]
    action["ltb_duration_ms"] = clip["times"][-1]
    action["ltb_events"] = json.dumps([(t, e) for t, e in zip(clip["times"], clip["events"]) if e],
                                      ensure_ascii=False)
    if bpy.app.version >= (4, 4, 0):
        slot = action.slots.new('OBJECT', rig.name)
        strip = action.layers.new("LTB").strips.new(type='KEYFRAME')
        curves = strip.channelbag(slot, ensure=True).fcurves
    else:
        curves = action.fcurves
    for frame, event in zip(times, clip.get("events", [])):
        if event:
            action.pose_markers.new(event).frame = round(frame)
    for index, name in enumerate(names):
        pose = rig.pose.bones[name]
        pose.rotation_mode = 'QUATERNION'
        rest = pose.bone.matrix_local
        if pose.parent:
            rest = pose.parent.bone.matrix_local.inverted() @ rest
        inverse = rest.inverted()
        previous = None
        keys = {}
        for time, samples in zip(times, clip["frames"]):
            values = samples[index]
            rotation = Quaternion(values[3:]).to_matrix().to_4x4()
            rotation.translation = Vector(values[:3])
            basis = inverse @ rotation
            q = basis.to_quaternion()
            if previous is not None and previous.dot(q) < 0:
                q.negate()
            previous = q
            keys[time] = (*basis.translation, *q)
        for component in range(7):
            prop = 'location' if component < 3 else 'rotation_quaternion'
            channel = component if component < 3 else component - 3
            curve = curves.new(pose.path_from_id(prop), index=channel)
            points = curve.keyframe_points
            samples = [(t, sample[component]) for t, sample in keys.items()]
            # Constant channels still reset a previous action's pose.
            if len(samples) > 2 and all(v == samples[0][1] for _, v in samples):
                samples = [samples[0], samples[-1]]
            points.add(len(samples))
            points.foreach_set("co", [v for pair in samples for v in pair])
            for point in points:
                point.interpolation = 'LINEAR'
            curve.update()
    animation = rig.animation_data_create()
    if animation.action is None:
        animation.action = action
        if bpy.app.version >= (4, 4, 0):
            animation.action_slot = slot
    return times[-1]


def import_selection(path, new_scene=False):
    path = Path(path)
    if not path.is_file() or path.suffix.lower() != ".obj":
        raise FileNotFoundError(f"Send models from CF Rez Manager first. Missing OBJ: {path}")
    before = set(bpy.data.objects)
    images = set(bpy.data.images)
    sidecar = path.with_suffix(".rig.jsonl")
    header = None
    if sidecar.exists():
        with sidecar.open(encoding="utf-8") as stream:
            header = json.loads(next(stream))
        if header["version"] != 1:
            raise ValueError("Update the CF Rez Manager add-on")
    geometry = not header or header["meshCount"] > 0
    if geometry:
        result = bpy.ops.wm.obj_import(filepath=str(path), use_split_objects=True)
    meshes = [obj for obj in bpy.data.objects if obj not in before and obj.type == "MESH"]
    if geometry and ("FINISHED" not in result or not meshes):
        raise RuntimeError("CF Rez Manager: no meshes imported")
    for image in set(bpy.data.images) - images:
        if image.source == "FILE" and not image.packed_file:
            image.pack()
    # Solid shading uses the active image node. Keep an existing scene's view settings.
    if new_scene and meshes:
        textured = False
        for material in {m for obj in meshes for m in obj.data.materials if m and m.node_tree}:
            for link in material.node_tree.links:
                if (link.to_socket.identifier == "Base Color" and
                        link.from_node.type == "TEX_IMAGE" and link.from_node.image):
                    material.node_tree.nodes.active = link.from_node
                    textured = True
                    break
        if textured and bpy.context.screen:
            for area in bpy.context.screen.areas:
                if area.type == "VIEW_3D":
                    area.spaces.active.shading.color_type = "TEXTURE"
    if header:
        by_id = {obj.name[:12]: obj for obj in meshes}
        end = 1
        with sidecar.open(encoding="utf-8") as stream:
            next(stream)
            for line in stream:
                data = json.loads(line)
                if data["type"] == "rig":
                    rig, names = make_armature(data, header)
                elif data["type"] == "mesh":
                    bind_mesh(by_id[data["id"]], data, rig, names)
                elif data["type"] == "static":
                    by_id[data["id"]]["ltb_skin_error"] = data["error"]
                elif data["type"] == "clip":
                    last = add_clip(rig, names, data)
                    if rig.animation_data.action["ltb_clip"] == data["name"]:
                        end = max(end, last)
        if new_scene and end > 1:
            bpy.context.scene.frame_end = math.ceil(end)
        bpy.context.view_layer.update()
    return len(meshes)


def selected_rig(context):
    obj = context.object
    if obj and obj.type == 'MESH':
        obj = obj.find_armature()
    return obj if obj and obj.type == 'ARMATURE' and obj.get("ltb_id") else None


# Blender uses the enum strings after the items callback returns.
_action_items = []


class CFREZ_OT_clip(bpy.types.Operator):
    bl_idname = "cfrez.clip"
    bl_label = "LTB Action"
    bl_property = "choice"
    bl_options = {"UNDO"}

    def items(self, context):
        return _action_items

    choice: bpy.props.EnumProperty(items=items)

    def invoke(self, context, event):
        rig = selected_rig(context)
        if not rig:
            return {'CANCELLED'}
        _action_items[:] = [(a.name, a.name, "") for a in bpy.data.actions
                            if a.get("ltb_id") == rig["ltb_id"]]
        context.window_manager.invoke_search_popup(self)
        return {'RUNNING_MODAL'}

    def execute(self, context):
        rig = selected_rig(context)
        action = bpy.data.actions.get(self.choice)
        if not rig or not action or action.get("ltb_id") != rig["ltb_id"]:
            return {'CANCELLED'}
        rig.data.pose_position = 'POSE'
        animation = rig.animation_data_create()
        animation.action = action
        if bpy.app.version >= (4, 4, 0):
            animation.action_slot = action.slots[0]
        context.scene.frame_start = 1
        context.scene.frame_end = max(2, math.ceil(action.frame_range[1]))
        context.scene.frame_set(1)
        return {'FINISHED'}


class CFREZ_PT_motion(bpy.types.Panel):
    bl_label = "CF Rez Manager"
    bl_space_type = 'VIEW_3D'
    bl_region_type = 'UI'
    bl_category = "CF Rez"

    @classmethod
    def poll(cls, context):
        return selected_rig(context) is not None

    def draw(self, context):
        rig = selected_rig(context)
        layout = self.layout
        layout.label(text=f"{len(rig.data.bones)} bones · {rig['ltb_actions']} actions")
        layout.prop(rig.data, "pose_position", expand=True)
        if rig.get("ltb_animation_error"):
            layout.label(text=rig["ltb_animation_error"], icon='ERROR')
        for path in json.loads(rig.get("ltb_unlinked", "[]")):
            layout.label(text=path, icon='UNLINKED')
        if rig.animation_data:
            action = rig.animation_data.action
            layout.operator("cfrez.clip", text=action.name if action else "Action", icon='VIEWZOOM')
            playing = context.screen.is_animation_playing
            layout.operator("screen.animation_play", text="", icon='PAUSE' if playing else 'PLAY')


class CFREZ_OT_import_selection(bpy.types.Operator):
    bl_idname = "import_scene.cf_rez_selection"
    bl_label = "CF Rez Manager"
    bl_description = "Import the most recent selection sent from CF Rez Manager"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        if context.mode != "OBJECT":
            self.report({"WARNING"}, "Switch to Object Mode first")
            return {"CANCELLED"}
        selection = Path(os.environ["LOCALAPPDATA"]) / "CFRezManager" / "blender-selection.json"
        if not selection.exists():
            self.report({"WARNING"}, "Send models from CF Rez Manager first")
            return {"CANCELLED"}
        try:
            data = json.loads(selection.read_text(encoding="utf-8"))
            count = import_selection(data["path"])
            missing = data.get("missing", 0)
        except (OSError, ValueError, KeyError, TypeError, RuntimeError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        if missing:
            self.report({"WARNING"}, f"{count} meshes imported, {missing} missing textures")
        else:
            self.report({"INFO"}, f"{count} meshes imported")
        return {"FINISHED"}


def menu_import(self, context):
    self.layout.operator(CFREZ_OT_import_selection.bl_idname)


def register():
    bpy.utils.register_class(CFREZ_OT_import_selection)
    bpy.utils.register_class(CFREZ_OT_clip)
    bpy.utils.register_class(CFREZ_PT_motion)
    bpy.types.TOPBAR_MT_file_import.append(menu_import)


def unregister():
    bpy.types.TOPBAR_MT_file_import.remove(menu_import)
    bpy.utils.unregister_class(CFREZ_PT_motion)
    bpy.utils.unregister_class(CFREZ_OT_clip)
    bpy.utils.unregister_class(CFREZ_OT_import_selection)


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(args) == 2 and args[0] == "--cf-rez-import":
        bpy.ops.wm.read_factory_settings(use_empty=True)
        register()
        try:
            import_selection(args[1], new_scene=True)
        except Exception as error:
            message = str(error)
            if not bpy.app.background:
                bpy.context.window_manager.popup_menu(
                    lambda menu, context: menu.layout.label(text=message),
                    title="CF Rez Manager", icon="ERROR")
            raise
    else:
        register()
