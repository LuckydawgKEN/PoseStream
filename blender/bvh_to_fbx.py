"""
PoseStream -- turn a captured BVH into an FBX a game engine can use.

    PoseStream app  ->  take.bvh  ->  [THIS SCRIPT]  ->  take.fbx  ->  Unity

WHY THIS IS SIMPLE, AND WHY IT USED TO BE HARD
    The obvious approach is to retarget inside Blender: constrain a skinned
    character to the BVH skeleton and bake. That was tried and it drifts --
    hips land exactly, but the error grows to ~20 cm by the head, because the
    BVH importer builds bones with their Y axis along the bone while the
    character FBX keeps Mixamo's own bone axes, so copying world orientations
    rotates each bone into the wrong frame.

    It is also unnecessary. Unity retargets humanoid animation natively: give
    it a rig whose bones carry standard Mixamo names and it builds an Avatar,
    and any clip on that Avatar plays on any other humanoid character. So this
    script does not retarget at all. It converts the capture into an FBX with
    the right bone names, and Unity does the rest -- the same workflow a studio
    uses for bought mocap.

WHAT IT PRODUCES
    By default: the motion skeleton plus the character's skinned mesh, so the
    file is a complete animated character you can scrub in Blender and drop
    straight into a scene. With --no-mesh: the animation only, which is what
    you want once the game already has the character.

USAGE
    blender --background --factory-startup --python bvh_to_fbx.py -- \
        --bvh take.bvh --out emote.fbx [--character YBot.fbx] [--name Wave]
        [--no-mesh] [--trim 12 340]
"""

import argparse
import json
import os
import sys

import bpy

MIXAMO = "mixamorig:"


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--bvh", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--character", default=None,
                   help="Skinned FBX whose mesh is attached for preview (optional).")
    p.add_argument("--name", default=None, help="Action name, e.g. the emote name.")
    p.add_argument("--no-mesh", action="store_true", help="Export the animation only.")
    p.add_argument("--trim", nargs=2, type=int, default=None,
                   metavar=("START", "END"), help="Keep only these frames.")
    return p.parse_args(argv)


def fcurve_count(action):
    """Blender 5.x keeps fcurves in slotted action channelbags."""
    if action is None:
        return 0
    try:
        return len(action.fcurves)
    except AttributeError:
        pass
    return sum(len(bag.fcurves)
               for layer in getattr(action, "layers", [])
               for strip in getattr(layer, "strips", [])
               for bag in getattr(strip, "channelbags", []))


def main():
    a = parse_args()
    report = {"bvh": os.path.basename(a.bvh)}
    bpy.ops.wm.read_factory_settings(use_empty=True)

    # ---- the capture -------------------------------------------------------
    # 0.01: the writer emits centimetres, Blender works in metres.
    bpy.ops.import_anim.bvh(filepath=a.bvh, global_scale=0.01,
                            axis_forward='-Z', axis_up='Y',
                            update_scene_fps=True, update_scene_duration=True)
    arm = bpy.context.selected_objects[0]
    arm.name = "PoseStream"

    scene = bpy.context.scene
    if a.trim:
        scene.frame_start, scene.frame_end = a.trim
    report["frames"] = [scene.frame_start, scene.frame_end]
    report["fps"] = scene.render.fps
    report["seconds"] = round((scene.frame_end - scene.frame_start + 1) / max(scene.render.fps, 1), 2)

    # ---- bone names Unity recognises --------------------------------------
    # The BVH writer replaces ':' with '_' because some importers dislike
    # colons. Unity's humanoid auto-mapping keys off the Mixamo names, so put
    # the colons back.
    renamed = 0
    for b in arm.data.bones:
        if b.name.startswith("mixamorig_"):
            b.name = MIXAMO + b.name[len("mixamorig_"):]
            renamed += 1
    report["bones"] = len(arm.data.bones)
    report["bones_renamed"] = renamed

    act = arm.animation_data.action if arm.animation_data else None
    if act is not None and a.name:
        act.name = a.name
    report["action"] = {"name": act.name if act else None, "fcurves": fcurve_count(act)}

    # ---- the mesh, for a file you can actually look at ---------------------
    # Bound by vertex-group name, which is why the rename above matters: the
    # character's groups are already called mixamorig:Hips and so on.
    attached = []
    if a.character and not a.no_mesh:
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=a.character, automatic_bone_orientation=False)
        new = [o for o in bpy.data.objects if o not in before]
        char_arm = next((o for o in new if o.type == 'ARMATURE'), None)
        for m in [o for o in new if o.type == 'MESH']:
            m.parent = arm
            m.matrix_world = arm.matrix_world
            for md in list(m.modifiers):
                if md.type == 'ARMATURE':
                    m.modifiers.remove(md)
            md = m.modifiers.new("Armature", 'ARMATURE')
            md.object = arm
            attached.append(m.name)
        if char_arm:
            bpy.data.objects.remove(char_arm, do_unlink=True)
    report["meshes"] = attached

    # ---- export ------------------------------------------------------------
    bpy.ops.object.select_all(action='DESELECT')
    arm.select_set(True)
    for name in attached:
        bpy.data.objects[name].select_set(True)
    bpy.context.view_layer.objects.active = arm

    os.makedirs(os.path.dirname(os.path.abspath(a.out)) or ".", exist_ok=True)
    bpy.ops.export_scene.fbx(
        filepath=a.out, use_selection=True,
        add_leaf_bones=False,          # Unity reads leaf bones as junk bones
        bake_anim=True, bake_anim_use_all_bones=True,
        bake_anim_use_nla_strips=False, bake_anim_use_all_actions=False,
        bake_anim_force_startend_keying=True, bake_anim_step=1.0,
        apply_unit_scale=True, armature_nodetype='NULL',
        path_mode='COPY', embed_textures=False,
    )
    report["out"] = a.out
    report["out_mb"] = round(os.path.getsize(a.out) / 1e6, 2)
    print("###JSON###" + json.dumps(report))


main()
