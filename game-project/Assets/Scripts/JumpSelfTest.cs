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
        {
            if (a == "-selftest") on = true;
            if (a == "-demo") { StartCoroutine(Demo()); enabled = false; return; }
        }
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

    /// <summary>"-demo": plays the game by itself for a screen recording --
    /// walk, run, jump, then every emote with the camera circling -- and quits.</summary>
    System.Collections.IEnumerator Demo()
    {
        var c = Object.FindFirstObjectByType<EmoteCharacter>();
        yield return new WaitForSeconds(1.5f);
        c.scriptedMove = Vector2.up;  yield return new WaitForSeconds(3f);      // walk
        c.scriptedRun = true;         yield return new WaitForSeconds(2.5f);    // run
        c.scriptedRun = false; c.scriptedMove = Vector2.zero;
        yield return new WaitForSeconds(1f);
        c.TryJump();                  yield return new WaitForSeconds(2f);      // jump
        foreach (var e in c.Emotes)
        {
            if (e.clip == null) continue;
            c.Play(e); c.scriptedOrbit = 20f;                                   // circle the emote
            yield return new WaitForSeconds(e.clip.length + 0.5f);
            c.scriptedOrbit = 0f;
            yield return new WaitForSeconds(0.8f);
        }
        Application.Quit();
    }
}
