using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The player character: walks around, and performs emotes that were captured
/// with PoseStream.
///
/// THE POINT OF THIS DEMO
///   Walking, running and idling are solved problems -- any asset library has
///   them, and capturing your own would be a waste of a mocap rig. What you
///   cannot download is a specific emote, a character's signature gesture, or
///   a scripted cutscene. Those are what motion capture is for. So the
///   locomotion here is stock animation and every emote is ours, captured with
///   the PoseStream app and brought in through Blender.
///
/// HOW THE EMOTES PLAY
///   Both the character and the captured clips are imported as HUMANOID, so
///   Unity retargets the capture onto this character by itself -- the clip was
///   recorded on one body and plays correctly on another. An
///   AnimatorOverrideController swaps the clip behind a single Emote state, so
///   any number of emotes need only one state in the controller.
///
///   Emotes are upper-body-safe only if the capture was; a full-body emote
///   stops the character, which is what you want for a performance anyway.
/// </summary>
[RequireComponent(typeof(CharacterController))]
public class EmoteCharacter : MonoBehaviour
{
    [System.Serializable]
    public class Emote
    {
        public string name = "Emote";
        public AnimationClip clip;
        [Tooltip("Key that plays it. Shown in the on-screen list.")]
        public KeyCode key = KeyCode.Alpha1;
    }

    [Header("Captured with PoseStream")]
    public List<Emote> emotes = new List<Emote>();

    [Header("Stock locomotion (not captured - see class comment)")]
    public AnimationClip idleClip;
    public AnimationClip walkClip;

    [Tooltip("The clip sitting in the controller's Emote state. Overriding is keyed on it, so it must be the same object the controller uses.")]
    public AnimationClip emotePlaceholder;

    [Header("Movement")]
    public float walkSpeed = 2.2f;
    public float turnSmoothing = 0.08f;
    public float gravity = -18f;

    [Header("Camera")]
    public Transform cameraRig;
    public float cameraDistance = 4.2f;
    public float cameraHeight = 1.7f;
    public float orbitSpeed = 140f;

    public string CurrentEmote { get; private set; }
    public bool IsEmoting { get { return emoteEndsAt > Time.time; } }
    public IReadOnlyList<Emote> Emotes { get { return emotes; } }

    Animator anim;
    CharacterController cc;
    AnimatorOverrideController overrides;
    float yaw, vSpeed, turnVel, emoteEndsAt;
    static readonly int SpeedHash = Animator.StringToHash("Speed");
    static readonly int EmoteHash = Animator.StringToHash("Emote");

    void Awake()
    {
        anim = GetComponent<Animator>();
        cc = GetComponent<CharacterController>();

        // One Emote state in the controller, its clip swapped per emote. The
        // alternative -- a state per emote -- means editing the controller
        // every time a new capture is added.
        if (anim.runtimeAnimatorController != null)
        {
            overrides = new AnimatorOverrideController(anim.runtimeAnimatorController);
            anim.runtimeAnimatorController = overrides;
        }
        if (cameraRig == null && Camera.main != null) cameraRig = Camera.main.transform;
        yaw = transform.eulerAngles.y;
    }

    void Update()
    {
        HandleEmoteKeys();
        Move();
        AimCamera();
    }

    void HandleEmoteKeys()
    {
        if (emotes == null) return;
        for (int i = 0; i < emotes.Count; i++)
        {
            var e = emotes[i];
            if (e != null && e.clip != null && Input.GetKeyDown(e.key)) Play(e);
        }
        if (Input.GetKeyDown(KeyCode.Escape)) StopEmote();
    }

    public void Play(Emote e)
    {
        if (e == null || e.clip == null || overrides == null || emotePlaceholder == null) return;
        // Keyed on the clip the controller actually references -- an override
        // controller maps clip-to-clip, not name-to-clip.
        overrides[emotePlaceholder] = e.clip;
        CurrentEmote = e.name;
        emoteEndsAt = Time.time + e.clip.length;
        anim.SetTrigger(EmoteHash);
    }

    public void StopEmote()
    {
        emoteEndsAt = 0f;
        CurrentEmote = null;
        anim.ResetTrigger(EmoteHash);
        anim.CrossFade("Locomotion", 0.15f);
    }

    void Move()
    {
        // Standing still during an emote: a captured performance looks wrong
        // sliding across the floor, and the whole point is to watch it.
        Vector3 wish = Vector3.zero;
        if (!IsEmoting)
        {
            float h = (Input.GetKey(KeyCode.A) ? -1 : 0) + (Input.GetKey(KeyCode.D) ? 1 : 0);
            float v = (Input.GetKey(KeyCode.S) ? -1 : 0) + (Input.GetKey(KeyCode.W) ? 1 : 0);
            Vector3 fwd = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0, yaw, 0) * Vector3.right;
            wish = Vector3.ClampMagnitude(fwd * v + right * h, 1f);
        }

        if (wish.sqrMagnitude > 0.001f)
        {
            float want = Mathf.Atan2(wish.x, wish.z) * Mathf.Rad2Deg;
            float y = Mathf.SmoothDampAngle(transform.eulerAngles.y, want, ref turnVel, turnSmoothing);
            transform.rotation = Quaternion.Euler(0, y, 0);
        }

        vSpeed = cc.isGrounded ? -1f : vSpeed + gravity * Time.deltaTime;
        cc.Move((wish * walkSpeed + Vector3.up * vSpeed) * Time.deltaTime);

        if (anim != null) anim.SetFloat(SpeedHash, wish.magnitude, 0.1f, Time.deltaTime);
    }

    void AimCamera()
    {
        if (cameraRig == null) return;
        // Right mouse orbits; the demo is meant to be watched from any angle.
        if (Input.GetMouseButton(1)) yaw += Input.GetAxis("Mouse X") * orbitSpeed * Time.deltaTime;

        Vector3 focus = transform.position + Vector3.up * cameraHeight;
        Vector3 back = Quaternion.Euler(0, yaw, 0) * Vector3.back;
        cameraRig.position = focus + back * cameraDistance + Vector3.up * 0.35f;
        cameraRig.rotation = Quaternion.LookRotation(focus - cameraRig.position, Vector3.up);
    }
}
