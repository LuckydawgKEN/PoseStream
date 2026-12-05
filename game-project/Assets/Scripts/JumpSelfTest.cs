using System.Text;
using UnityEngine;

/// <summary>
/// Runs the real game and reports what the Animator actually does during a
/// jump. Inert unless "-selftest" is on the command line.
///
/// Needed because the controller can look perfectly wired in the editor --
/// right state, right clip, right transitions -- and still play nothing at
/// runtime. Only a running build settles it.
/// </summary>
public class JumpSelfTest : MonoBehaviour
{
    EmoteCharacter ec;
    Animator anim;
    float t0;
    bool armed, fired;
    readonly StringBuilder log = new StringBuilder();

    void Start()
    {
        bool on = false;
        foreach (var a in System.Environment.GetCommandLineArgs())
            if (a == "-selftest") on = true;
        if (!on) { enabled = false; return; }

        ec = Object.FindFirstObjectByType<EmoteCharacter>();
        anim = ec ? ec.GetComponent<Animator>() : null;
        t0 = Time.time;
        armed = true;
        Debug.Log("SELFTEST: armed");
    }

    void Update()
    {
        if (!armed || anim == null) return;
        float t = Time.time - t0;

        if (!fired && t > 1.0f)
        {
            fired = true;
            bool ok = ec.TryJump();
            Debug.Log("SELFTEST: TryJump returned " + ok);
        }

        if (fired)
        {
            // Track a bone too: normalizedTime advancing proves the state is
            // running, but only a moving bone proves the pose is changing.
            var kneeT = anim.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            float knee = kneeT ? kneeT.position.y - ec.transform.position.y : -1f;
            var st = anim.GetCurrentAnimatorStateInfo(0);
            var nx = anim.GetNextAnimatorStateInfo(0);
            log.AppendLine(string.Format(
                "  t={0:0.00} state={1} norm={2:0.000} len={3:0.00} inTransition={4} next={5} airborne={6} y={7:0.000}",
                t,
                st.IsName("Jump") ? "Jump" : st.IsName("Locomotion") ? "Locomotion" : st.IsName("Emote") ? "Emote" : "?",
                st.normalizedTime, st.length, anim.IsInTransition(0),
                nx.IsName("Jump") ? "Jump" : nx.IsName("Locomotion") ? "Locomotion" : "-",
                anim.GetBool("Airborne"), ec.transform.position.y) + string.Format(" knee={0:0.000}", knee));
        }

        if (fired && t > 3.5f)
        {
            Debug.Log("SELFTEST RESULT\n" + log.ToString());
            armed = false;
            Application.Quit();
        }
    }
}
