"""Open an animated FBX in the Blender UI and play it -- for demo recordings.
    blender --factory-startup --python blender/preview.py -- emote.fbx [seconds]
Quits after `seconds` (default 15) so a recording script can carry on."""
import bpy, sys

args = sys.argv[sys.argv.index("--") + 1:]
path, secs = args[0], float(args[1]) if len(args) > 1 else 15.0

for o in list(bpy.data.objects):          # the factory cube, camera, light
    bpy.data.objects.remove(o, do_unlink=True)
bpy.ops.import_scene.fbx(filepath=path)
arm = next(o for o in bpy.data.objects if o.type == 'ARMATURE')
s, e = arm.animation_data.action.frame_range
sc = bpy.context.scene
sc.frame_start, sc.frame_end = int(s), int(e)
sc.render.fps = 30

def start():
    for area in bpy.context.screen.areas:
        if area.type == 'VIEW_3D':
            sp = area.spaces[0]
            sp.shading.type = 'SOLID'   # exported textures are not embedded; solid never shows pink
            sp.overlay.show_floor = True
            r3d = sp.region_3d
            from mathutils import Euler, Vector
            r3d.view_perspective = 'PERSP'
            r3d.view_rotation = Euler((1.45, 0, 0.35)).to_quaternion()
            r3d.view_location = Vector((0, 0, 0.95))
            r3d.view_distance = 4.2
            with bpy.context.temp_override(area=area, region=area.regions[-1]):
                bpy.ops.screen.animation_play()
            break
    return None

bpy.app.timers.register(start, first_interval=1.0)
def stop():
    bpy.ops.wm.quit_blender()
    return None

bpy.app.timers.register(stop, first_interval=secs)
