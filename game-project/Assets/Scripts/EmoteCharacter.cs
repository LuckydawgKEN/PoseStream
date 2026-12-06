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
    public AnimationClip runClip;
    public AnimationClip jumpClip;

    [Tooltip("The clip sitting in the controller's Emote state. Overriding is keyed on it, so it must be the same object the controller uses.")]
    public AnimationClip emotePlaceholder;

    [Header("Movement")]
    public float walkSpeed = 2.2f;
    public float runSpeed = 5.0f;
    [Tooltip("On: hold Shift to run, as most games do. Off: tap Shift to switch between walking and running.")]
    public bool holdToRun = true;
    public float turnSmoothing = 0.08f;
    public float gravity = -18f;
    [Tooltip("Peak height in metres. The launch speed is derived from this and gravity, so the arc stays right if either changes.")]
    public float jumpHeight = 1.1f;

    [Header("Camera")]
    public Transform cameraRig;
    public float cameraDistance = 4.2f;
    public float cameraHeight = 1.7f;
    public float orbitSpeed = 140f;
    [Tooltip("Right-drag up/down tilts between these angles (degrees). Negative looks up from below the shoulder.")]
    public float minPitch = -10f, maxPitch = 75f;
    [Tooltip("Mouse wheel zooms between these distances (metres).")]
    public float minDistance = 1.2f, maxDistance = 12f;
    public float zoomSpeed = 1.2f;

    // Set by the -demo mode (JumpSelfTest) to play the game without a keyboard.
    [HideInInspector] public Vector2 scriptedMove;
    [HideInInspector] public bool scriptedRun;
    [HideInInspector] public float scriptedOrbit;

    public string CurrentEmote { get; private set; }
    public bool IsEmoting { get { return emoteEndsAt > Time.time; } }
    /// <summary>Running right now (for the HUD).</summary>
    public bool IsRunning { get; private set; }
    /// <summary>Is a run clip even available? Without one, Shift does nothing.</summary>
    public bool CanRun { get { return runClip != null; } }
    /// <summary>Is a jump clip available? Without one, Space does nothing.</summary>
    public bool CanJump { get { return jumpClip != null; } }
    public bool IsAirborne { get; private set; }
    public IReadOnlyList<Emote> Emotes { get { return emotes; } }

    Animator anim;
    CharacterController cc;
    AnimatorOverrideController overrides;
    float yaw, pitch = 12f, vSpeed, turnVel, emoteEndsAt;
    bool runToggled;
    static readonly int SpeedHash = Animator.StringToHash("Speed");
    static readonly int EmoteHash = Animator.StringToHash("Emote");
    static readonly int JumpHash = Animator.StringToHash("Jump");
    static readonly int AirborneHash = Animator.StringToHash("Airborne");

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
        bool shift = scriptedRun || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (!holdToRun && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift)))
            runToggled = !runToggled;

        Vector3 wish = Vector3.zero;
        if (!IsEmoting)
        {
            float h = scriptedMove.x + (Input.GetKey(KeyCode.A) ? -1 : 0) + (Input.GetKey(KeyCode.D) ? 1 : 0);
            float v = scriptedMove.y + (Input.GetKey(KeyCode.S) ? -1 : 0) + (Input.GetKey(KeyCode.W) ? 1 : 0);
            Vector3 fwd = Quaternion.Euler(0, yaw, 0) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0, yaw, 0) * Vector3.right;
            wish = Vector3.ClampMagnitude(fwd * v + right * h, 1f);
        }

        // Only count as running when actually moving: a run clip playing on the
        // spot because Shift is held looks broken.
        IsRunning = CanRun && wish.sqrMagnitude > 0.001f && (holdToRun ? shift : runToggled);

        // Jump. Grounded is read before Move() this frame, so it reflects where
        // the controller actually ended up last frame.
        if (Input.GetKeyDown(KeyCode.Space)) TryJump();

        if (wish.sqrMagnitude > 0.001f)
        {
            float want = Mathf.Atan2(wish.x, wish.z) * Mathf.Rad2Deg;
            float y = Mathf.SmoothDampAngle(transform.eulerAngles.y, want, ref turnVel, turnSmoothing);
            transform.rotation = Quaternion.Euler(0, y, 0);
        }

        float speed = IsRunning ? runSpeed : walkSpeed;
        // -1 rather than 0 when grounded: a small downward bias keeps the
        // controller in contact, otherwise isGrounded flickers on slopes.
        if (cc.isGrounded && vSpeed <= 0f) { vSpeed = -1f; IsAirborne = false; }
        else vSpeed += gravity * Time.deltaTime;
        cc.Move((wish * speed + Vector3.up * vSpeed) * Time.deltaTime);
        if (anim != null) anim.SetBool(AirborneHash, IsAirborne);

        // The blend tree is keyed 0 idle / 0.5 walk / 1 run, so a half value
        // means walking regardless of how fast the character actually moves.
        float target = wish.magnitude * (IsRunning ? 1f : 0.5f);
        if (anim != null) anim.SetFloat(SpeedHash, target, 0.12f, Time.deltaTime);
    }

    /// <summary>Jump if we can. Exposed so a self-test can fire it without input.</summary>
    public bool TryJump()
    {
        if (!CanJump || IsEmoting || !cc.isGrounded) return false;
        // v from the wanted height, so the arc survives a change to either.
        vSpeed = Mathf.Sqrt(2f * Mathf.Abs(gravity) * jumpHeight);
        IsAirborne = true;
        anim.SetBool(AirborneHash, true);   // before the trigger, so the exit
                                            // condition cannot be true on entry
        anim.SetTrigger(JumpHash);
        return true;
    }

    void AimCamera()
    {
        if (cameraRig == null) return;
        // Right-drag orbits all the way round and tilts up and down; the wheel
        // zooms. An emote is meant to be watched from any angle, close up or
        // from across the arena. Yaw also steers WASD, so "forward" is always
        // away from the camera.
        if (Input.GetMouseButton(1))
        {
            yaw += Input.GetAxis("Mouse X") * orbitSpeed * Time.deltaTime;
            pitch -= Input.GetAxis("Mouse Y") * orbitSpeed * Time.deltaTime;
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        }
        yaw += scriptedOrbit * Time.deltaTime;
        float wheel = Input.mouseScrollDelta.y;
        if (Mathf.Abs(wheel) > 0.01f)
            // Multiplicative, so each notch feels the same near and far.
            cameraDistance = Mathf.Clamp(cameraDistance * Mathf.Pow(1f / (1f + 0.1f * zoomSpeed), wheel),
                                         minDistance, maxDistance);

        Vector3 focus = transform.position + Vector3.up * cameraHeight;
        Vector3 pos = focus + Quaternion.Euler(pitch, yaw, 0) * Vector3.back * cameraDistance;
        // Never dip below the floor when tilted low.
        pos.y = Mathf.Max(pos.y, transform.position.y + 0.15f);
        cameraRig.position = pos;
        cameraRig.rotation = Quaternion.LookRotation(focus - pos, Vector3.up);
    }
}
