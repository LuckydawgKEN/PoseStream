"""
PoseStream -- retarget a captured BVH onto a skinned character and export FBX.

This is step 2 of the pipeline the game uses:

    PoseStream app  ->  take.bvh  ->  [THIS SCRIPT]  ->  character.fbx  ->  Unity

The BVH carries motion only: a 65-bone skeleton with no mesh. The character FBX
carries a skinned mesh whose vertex groups are named after the same bones. This
script drives the character's skeleton from the BVH and bakes the result into
the character's own action, so the exported FBX is a normal animated character
that any engine can use.

WHY THIS WORKS WITHOUT A RETARGETING ADD-ON
    Both skeletons are the same Mixamo rig: 65 bones, matching names (the BVH
    writer replaces ':' with '_' because some importers dislike colons) and
    matching proportions. So it is a bone-for-bone copy, not true retargeting
    between different skeletons -- no Rokoko or Auto-Rig Pro needed.

    Rotations are copied in WORLD space rather than local, because the two
    skeletons' rest poses are not identical: the BVH rest pose comes from the
    file's OFFSET block (bones with no roll), while the character's comes from
    its FBX bind pose. Copying local rotations would bake that difference into
    every frame; copying world orientations reproduces the pose regardless.

USAGE
    blender --background --factory-startup --python retarget_bvh_to_character.py -- \
        --bvh take.bvh --character YBot.fbx --out emote.fbx [--name Wave] [--no-mesh]

It verifies itself: after baking it compares every bone's world position
against the BVH's and fails loudly if they disagree.
"""

import argparse
import json
import os
import sys

import bpy
from mathutils import Vector

# Bone-name forms differ only by this separator.
def norm(name):
    return name.replace("mixamorig_", "").replace("mixamorig:", "")


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--bvh", required=True)
    p.add_argument("--character", required=True)
    p.add_argument("--out", required=True)
    p.add_argument("--name", default=None, help="Action name, e.g. the emote name.")
    p.add_argument("--no-mesh", action="store_true",
                   help="Export the animated skeleton only (smaller; use when the game already has the character).")
    p.add_argument("--tolerance-cm", type=float, default=2.0)
    return p.parse_args(argv)


def fcurve_count(action):
    """Blender 5.x moved fcurves into slotted action channelbags."""
    if action is None:
        return 0
    try:
        return len(action.fcurves)
    except AttributeError:
        pass
    n = 0
    for layer in getattr(action, "layers", []):
        for strip in getattr(layer, "strips", []):
            for bag in getattr(strip, "channelbags", []):
                n += len(bag.fcurves)
    return n


def world_head(arm, bone_name):
    return (arm.matrix_world @ arm.pose.bones[bone_name].matrix).translation


def main():
    a = parse_args()
    report = {"bvh": os.path.basename(a.bvh), "character": os.path.basename(a.character)}

    bpy.ops.wm.read_factory_settings(use_empty=True)

    # ---- 1. the motion -----------------------------------------------------
    # global_scale 0.01: the BVH is in centimetres (the writer's convention),
    # Blender works in metres. axis Y-up matches the file's header.
    bpy.ops.import_anim.bvh(filepath=a.bvh, global_scale=0.01,
                            axis_forward='-Z', axis_up='Y',
                            update_scene_fps=True, update_scene_duration=True)
    src = bpy.context.selected_objects[0]
    src.name = "PoseStream_Motion"

    scene = bpy.context.scene
    f0, f1 = scene.frame_start, scene.frame_end
    report["frames"] = [f0, f1]
    report["fps"] = scene.render.fps
    report["seconds"] = round((f1 - f0 + 1) / max(scene.render.fps, 1), 2)

    # ---- 2. the character --------------------------------------------------
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=a.character, automatic_bone_orientation=False)
    imported = [o for o in bpy.data.objects if o not in before]
    dst = next((o for o in imported if o.type == 'ARMATURE'), None)
    meshes = [o for o in imported if o.type == 'MESH']
    if dst is None:
        raise SystemExit("No armature found in " + a.character)
    dst.name = "Character"
    report["meshes"] = [m.name for m in meshes]

    # The character FBX may carry its own idle clip; the mocap replaces it.
    if dst.animation_data:
        dst.animation_data_clear()

    # ---- 3. pair the bones -------------------------------------------------
    src_by = {norm(b.name): b.name for b in src.data.bones}
    pairs = [(src_by[norm(b.name)], b.name) for b in dst.data.bones if norm(b.name) in src_by]
    missing = [b.name for b in dst.data.bones if norm(b.name) not in src_by]
    report["bones_matched"] = len(pairs)
    report["bones_unmatched"] = missing
    if len(pairs) < 20:
        raise SystemExit("Only %d bones matched -- the skeletons are not the same rig." % len(pairs))

    # ---- 4. drive the character from the motion ----------------------------
    root = norm(dst.data.bones[0].name)
    for s_name, d_name in pairs:
        pb = dst.pose.bones[d_name]
        c = pb.constraints.new('COPY_ROTATION')
        c.target, c.subtarget = src, s_name
        c.target_space = c.owner_space = 'WORLD'
        # Only the root carries translation; every other bone is rotation-only,
        # so limb lengths stay the character's own.
        if norm(d_name) == root:
            cl = pb.constraints.new('COPY_LOCATION')
            cl.target, cl.subtarget = src, s_name
            cl.target_space = cl.owner_space = 'WORLD'

    # ---- 5. bake -----------------------------------------------------------
    bpy.ops.object.select_all(action='DESELECT')
    dst.select_set(True)
    bpy.context.view_layer.objects.active = dst
    bpy.ops.object.mode_set(mode='POSE')
    bpy.ops.pose.select_all(action='SELECT')
    bpy.ops.nla.bake(frame_start=f0, frame_end=f1, step=1,
                     only_selected=True, visual_keying=True,
                     clear_constraints=True, clear_parents=False,
                     use_current_action=False, bake_types={'POSE'})
    bpy.ops.object.mode_set(mode='OBJECT')

    act = dst.animation_data.action if dst.animation_data else None
    if act is None:
        raise SystemExit("Bake produced no action.")
    if a.name:
        act.name = a.name
    report["action"] = {"name": act.name, "fcurves": fcurve_count(act)}

    # ---- 6. verify against the source before exporting ---------------------
    # The bake is only trustworthy if the character now stands where the motion
    # says. Sample across the take and compare every bone.
    checks = [f0, (f0 + f1) // 3, (f0 + f1) // 2, (2 * (f0 + f1)) // 3, f1]
    worst, worst_at = 0.0, None
    for fr in checks:
        scene.frame_set(fr)
        bpy.context.view_layer.update()
        for s_name, d_name in pairs:
            d = (world_head(dst, d_name) - world_head(src, s_name)).length
            if d > worst:
                worst, worst_at = d, (fr, d_name)
    report["verify"] = {
        "worst_error_cm": round(worst * 100, 3),
        "worst_at": {"frame": worst_at[0], "bone": worst_at[1]} if worst_at else None,
        "tolerance_cm": a.tolerance_cm,
        "passed": worst * 100 <= a.tolerance_cm,
    }
    if not report["verify"]["passed"]:
        print("###JSON###" + json.dumps(report))
        raise SystemExit("Retarget verification FAILED: worst %.2f cm" % (worst * 100))

    # ---- 7. export ---------------------------------------------------------
    bpy.ops.object.select_all(action='DESELECT')
    dst.select_set(True)
    if not a.no_mesh:
        for m in meshes:
            m.select_set(True)
    else:
        for m in meshes:
            bpy.data.objects.remove(m, do_unlink=True)
    bpy.context.view_layer.objects.active = dst
    bpy.data.objects.remove(src, do_unlink=True)   # motion rig is not shipped

    os.makedirs(os.path.dirname(os.path.abspath(a.out)) or ".", exist_ok=True)
    bpy.ops.export_scene.fbx(
        filepath=a.out, use_selection=True,
        add_leaf_bones=False,            # Unity treats leaf bones as extra junk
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
