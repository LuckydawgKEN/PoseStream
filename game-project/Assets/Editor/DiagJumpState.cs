using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class DiagJumpState
{
    public static void Run()
    {
        var sb = new StringBuilder("###JSTATE###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");
        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        var anim = ec.GetComponent<Animator>();
        var ctrl = anim.runtimeAnimatorController as AnimatorController;
        var sm = ctrl.layers[0].stateMachine;

        foreach (var cs in sm.states)
        {
            var s = cs.state;
            string motion = s.motion == null ? "NULL" : s.motion.name + " (" + s.motion.GetType().Name + ")";
            sb.AppendLine(string.Format("state {0,-12} speed={1,-5} motion={2}", s.name, s.speed, motion));
            foreach (var tr in s.transitions)
                sb.AppendLine(string.Format("    -> {0,-12} exitTime={1,-6} offset={2,-5} dur={3,-5} conds={4}",
                    tr.destinationState ? tr.destinationState.name : "?",
                    tr.hasExitTime ? tr.exitTime.ToString("0.00") : "none",
                    tr.offset.ToString("0.00"), tr.duration.ToString("0.00"),
                    string.Join("+", tr.conditions.Select(c => c.parameter + " " + c.mode))));
        }
        sb.AppendLine("default state : " + sm.defaultState.name);
        sb.AppendLine("ec.jumpClip   : " + (ec.jumpClip == null ? "NULL" : ec.jumpClip.name
                      + "  len=" + ec.jumpClip.length.ToString("0.00")));
        sb.AppendLine("ec.CanJump    : " + ec.CanJump);
        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
