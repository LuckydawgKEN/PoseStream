using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Checks the jump wiring and the arena walls, headlessly. Both are easy to
/// get silently wrong: a Jump state with no transition never plays, and a
/// barrier whose collider is too short is only discovered by jumping over it.
/// </summary>
public static class VerifyArena
{
    public static void Run()
    {
        var sb = new StringBuilder("###ARENA###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");

        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        var ctrl = ec.GetComponent<Animator>().runtimeAnimatorController as AnimatorController;

        // ---- jump ----
        sb.AppendLine("CanJump      : " + ec.CanJump + "   clip=" + (ec.jumpClip ? ec.jumpClip.name : "none"));
        sb.AppendLine("jumpHeight   : " + ec.jumpHeight + " m   gravity=" + ec.gravity);
        float v = Mathf.Sqrt(2f * Mathf.Abs(ec.gravity) * ec.jumpHeight);
        sb.AppendLine("launch speed : " + v.ToString("0.00") + " m/s   air time="
                      + (2f * v / Mathf.Abs(ec.gravity)).ToString("0.00") + "s");

        var sm = ctrl.layers[0].stateMachine;
        var jumpState = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == "Jump");
        bool hasJumpState = jumpState != null;
        var loco = sm.states.Select(s => s.state).First(s => s.name == "Locomotion");
        bool intoJump = loco.transitions.Any(tr => tr.destinationState == jumpState);
        bool outOfJump = hasJumpState && jumpState.transitions.Any(tr => tr.destinationState == loco);
        var pars = ctrl.parameters.Select(p => p.name).ToList();
        sb.AppendLine("Jump state   : " + hasJumpState + "   in=" + intoJump + "  out=" + outOfJump);
        sb.AppendLine("parameters   : " + string.Join(", ", pars));

        // ---- barriers ----
        var root = GameObject.Find("Barriers");
        var boxes = root ? root.GetComponentsInChildren<BoxCollider>() : new BoxCollider[0];
        sb.AppendLine("barriers     : " + boxes.Length);
        float minTop = float.MaxValue;
        var bounds = new Bounds(Vector3.zero, Vector3.zero);
        foreach (var b in boxes)
        {
            float top = b.transform.position.y + b.center.y + b.size.y * 0.5f;
            minTop = Mathf.Min(minTop, top);
            bounds.Encapsulate(b.bounds);
            sb.AppendLine(string.Format("   {0,-10} centre=({1,6:0.0},{2,5:0.0}) top={3:0.0}m",
                b.name, b.transform.position.x, b.transform.position.z, top));
        }
        sb.AppendLine("arena span   : " + bounds.size.x.ToString("0.0") + " x " + bounds.size.z.ToString("0.0") + " m");

        var floor = GameObject.Find("Floor");
        float floorHalf = floor ? floor.GetComponent<Renderer>().bounds.extents.x : 0f;
        sb.AppendLine("floor half   : " + floorHalf.ToString("0.0") + " m");

        bool wallsTallEnough = boxes.Length == 4 && minTop > ec.jumpHeight + 1.0f;
        bool insideFloor = boxes.Length == 4 && bounds.size.x <= floorHalf * 2f + 1f;
        sb.AppendLine("4 walls      : " + (boxes.Length == 4));
        sb.AppendLine("unjumpable   : " + wallsTallEnough + "  (lowest top " + minTop.ToString("0.0")
                      + "m vs jump " + ec.jumpHeight + "m)");
        sb.AppendLine("within floor : " + insideFloor);
        sb.AppendLine("RESULT : " + ((hasJumpState && intoJump && outOfJump && wallsTallEnough && insideFloor)
            ? "PASS - Space jumps, walls hold" : "FAIL"));

        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
