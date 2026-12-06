"""
PoseStream -- turn a captured BVH into an FBX a game engine can use.

    PoseStream app  ->  take.bvh  ->  [THIS SCRIPT]  ->  take.fbx  ->  Unity

TWO OUTPUTS, TWO JOBS
    For the GAME (--no-mesh): the animation only, on the capture skeleton,
    with Mixamo bone names. Unity's Humanoid system retargets it onto
    whatever character the game uses -- the same workflow a studio uses for
    bought mocap -- so nothing is retargeted here.

    For BLENDER (--character skin.fbx): the capture transferred onto that
    skin's own skeleton, so you can open the file and watch the character
    perform the emote. See retarget() for how, and for why an earlier
    constraint-based retarget drifted ~20 cm by the head.

    Mixamo serves skins as FBX 6.1, which Blender cannot import; run
    convert-skins.ps1 first and pass the copy from Skins/Blender.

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


def retarget(src, dst, f0, f1, action_name):
    """Transfer the capture on `src` onto the skin skeleton `dst`, in place.

    WHAT THE CAPTURE ACTUALLY CONTAINS
        The PoseStream writer stores each joint's OFFSET in its parent's local
        frame (e.g. LeftLeg at 0 40.6 0 -- along the thigh), and the rotation
        channels are the rig's absolute local rotations. So the BVH "rest pose"
        is every bone pointing straight up -- not a body pose at all -- and
        anything defined relative to it (a rest-relative retarget) folds the
        limbs. What IS trustworthy every frame: the world orientation of each
        bone, and the world position of each joint.

    THE TRANSFER, PER BONE, PER FRAME
        1. orientation: take the capture bone's world rotation, expressed in
           the same convention the skin uses (both are Mixamo rigs, Y along
           the bone) -- this supplies the twist;
        2. direction: swing that orientation so the bone points exactly from
           its captured joint to its captured child joint.
        Step 2 is what removes drift: each segment is aimed at measured joint
        positions rather than accumulated down the chain, so an error at the
        hips cannot grow by the head. (The earlier constraint-based attempt
        copied orientations only and drifted ~20 cm.)

        Joints stay where the skin's own skeleton puts them, so a taller or
        shorter character keeps its proportions; only the hips travel, scaled
        by leg length.
    Returns the measured fit for the report.
    """
    import math
    from mathutils import Matrix, Vector

    sw, dw = src.matrix_world, dst.matrix_world
    dw_inv, dwq = dw.inverted(), dw.to_quaternion()
    srest = {b.name: (sw @ b.matrix_local).to_quaternion() for b in src.data.bones}
    drest_local = {b.name: b.matrix_local.copy() for b in dst.data.bones}
    drest_q = {b.name: (dw @ b.matrix_local).to_quaternion() for b in dst.data.bones}
    drest_head = {b.name: dw @ b.head_local for b in dst.data.bones}
    mapped = set(src.pose.bones.keys()) & set(dst.pose.bones.keys())

    def aim_child(b):
        """The child that defines the bone's direction: the chain continues
        through Spine / Neck / middle finger when there is a choice."""
        kids = [c for c in b.children if c.name in mapped]
        for pref in ("Spine", "Neck", "Head", "Middle"):
            for c in kids:
                if pref in c.name:
                    return c.name
        return kids[0].name if kids else None
    aim = {b.name: aim_child(b) for b in dst.data.bones}
    # segment direction in the bone's own frame, from the skin's rest pose
    local_dir = {}
    for n, c in aim.items():
        if c:
            v = drest_head[c] - drest_head[n]
            if v.length > 1e-6:
                local_dir[n] = drest_q[n].inverted() @ v.normalized()

    def leg(arm):
        mw, total = arm.matrix_world, 0.0
        for n in (MIXAMO + "LeftUpLeg", MIXAMO + "LeftLeg"):
            if n in arm.data.bones:
                b = arm.data.bones[n]
                total += ((mw @ b.tail_local) - (mw @ b.head_local)).length
        return total
    def leg_pose(arm):    # the capture's rest bones are not body-shaped; use joints
        mw = arm.matrix_world
        h = [mw @ arm.pose.bones[MIXAMO + n].head for n in ("LeftUpLeg", "LeftLeg", "LeftFoot")]
        return (h[1] - h[0]).length + (h[2] - h[1]).length
    hips = next(b.name for b in dst.data.bones if b.parent is None)
    scene = bpy.context.scene
    scene.frame_set(f0)
    ratio = leg(dst) / max(leg_pose(src), 1e-6)
    s_h0 = (sw @ src.pose.bones[hips].head).copy() if hips in mapped else None
    d_h0 = drest_head[hips]

    order, stack = [], [b for b in dst.data.bones if b.parent is None]
    while stack:
        b = stack.pop(0); order.append(b); stack.extend(b.children)

    dst.animation_data_create()
    dst.animation_data.action = bpy.data.actions.new(action_name)
    for pb in dst.pose.bones:
        pb.rotation_mode = 'QUATERNION'

    raw_err = fit_err = 0.0
    for f in range(f0, f1 + 1):
        scene.frame_set(f)
        shead = {n: sw @ src.pose.bones[n].head for n in mapped}
        M = {}
        for b in order:
            n = b.name
            if b.parent is None:
                head = drest_local[n].translation.copy()
            else:
                head = (M[b.parent.name] @ (drest_local[b.parent.name].inverted()
                                             @ drest_local[n])).translation
            if n in mapped:
                q = (sw @ src.pose.bones[n].matrix).to_quaternion() @ srest[n].inverted()
                c = aim[n]
                if c and n in local_dir:
                    want = shead[c] - shead[n]
                    if want.length > 1e-6:
                        want.normalize()
                        have = q @ local_dir[n]
                        raw_err = max(raw_err, have.angle(want, 0.0))
                        q = have.rotation_difference(want) @ q
                if n == hips and s_h0 is not None:
                    head = dw_inv @ (d_h0 + (shead[n] - s_h0) * ratio)
            else:   # not captured: keep the rest pose relative to the parent
                pq = (dw @ M[b.parent.name]).to_quaternion() if b.parent else dwq
                pr = drest_q[b.parent.name] if b.parent else dwq
                q = pq @ pr.inverted() @ drest_q[n]
            M[n] = Matrix.Translation(head) @ (dwq.inverted() @ q).to_matrix().to_4x4()
            parent_rel = (drest_local[n] if b.parent is None else
                          drest_local[b.parent.name].inverted() @ drest_local[n])
            base = M[b.parent.name] if b.parent else Matrix.Identity(4)
            pb = dst.pose.bones[n]
            pb.matrix_basis = parent_rel.inverted() @ base.inverted() @ M[n]
            pb.keyframe_insert("rotation_quaternion", frame=f)
            if n == hips:
                pb.keyframe_insert("location", frame=f)
        # independent check: do the skin's segments point where the capture's do?
        if f in (f0, (f0 + f1) // 2, f1):
            bpy.context.view_layer.update()
            dhead = {n: dw @ dst.pose.bones[n].head for n in dst.pose.bones.keys()}
            for n, c in aim.items():
                if c and n in mapped:
                    a_, b_ = dhead[c] - dhead[n], shead[c] - shead[n]
                    if a_.length > 1e-6 and b_.length > 1e-6:
                        fit_err = max(fit_err, a_.angle(b_))
    return {"hips_scale": round(ratio, 3), "frames": f1 - f0 + 1,
            "orientation_only_error_deg": round(math.degrees(raw_err), 1),
            "segment_direction_error_deg": round(math.degrees(fit_err), 3)}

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

    # ---- the skin, for a file you can actually look at ---------------------
    # The skin keeps its OWN skeleton and the capture is transferred onto it.
    # Moving the skin's mesh onto the capture skeleton only works when the two
    # skeletons share a rest pose (true for YBot, which the writer's skeleton
    # came from, false for any other character -- the mesh explodes).
    export_arm, attached = arm, []
    if a.character and not a.no_mesh:
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=a.character, automatic_bone_orientation=False)
        new = [o for o in bpy.data.objects if o not in before]
        char_arm = next((o for o in new if o.type == 'ARMATURE'), None)
        if char_arm is None:
            raise SystemExit("--character has no armature: " + a.character)
        report["retarget"] = retarget(arm, char_arm, scene.frame_start, scene.frame_end,
                                      a.name or "Take")
        attached = [o.name for o in new if o.type == 'MESH']
        export_arm = char_arm
        bpy.data.objects.remove(arm, do_unlink=True)
    report["meshes"] = attached

    # ---- export ------------------------------------------------------------
    bpy.ops.object.select_all(action='DESELECT')
    export_arm.select_set(True)
    for name in attached:
        bpy.data.objects[name].select_set(True)
    bpy.context.view_layer.objects.active = export_arm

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
