bl_info = {
    "name": "CF Rez Manager",
    "author": "CF Rez Manager",
    "version": (1, 0, 0),
    "blender": (4, 0, 0),
    "location": "File > Import > CF Rez Manager",
    "category": "Import-Export",
}

import json
import os
from pathlib import Path
import sys

import bpy


def import_selection(path):
    path = Path(path)
    if not path.is_file() or path.suffix.lower() != ".obj":
        raise FileNotFoundError(f"Send models from CF Rez Manager first. Missing OBJ: {path}")
    before = set(bpy.data.objects)
    images = set(bpy.data.images)
    result = bpy.ops.wm.obj_import(filepath=str(path), use_split_objects=True)
    meshes = [obj for obj in bpy.data.objects if obj not in before and obj.type == "MESH"]
    if "FINISHED" not in result or not meshes:
        raise RuntimeError("CF Rez Manager: no meshes imported")
    for image in set(bpy.data.images) - images:
        if image.source == "FILE" and not image.packed_file:
            image.pack()
    return len(meshes)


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
    bpy.types.TOPBAR_MT_file_import.append(menu_import)


def unregister():
    bpy.types.TOPBAR_MT_file_import.remove(menu_import)
    bpy.utils.unregister_class(CFREZ_OT_import_selection)


if __name__ == "__main__":
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(args) == 2 and args[0] == "--cf-rez-import":
        bpy.ops.wm.read_factory_settings(use_empty=True)
        try:
            import_selection(args[1])
        except Exception as error:
            message = str(error)
            if not bpy.app.background:
                bpy.context.window_manager.popup_menu(
                    lambda menu, context: menu.layout.label(text=message),
                    title="CF Rez Manager", icon="ERROR")
            raise
    else:
        register()
