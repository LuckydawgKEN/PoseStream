"""
SubjectLock -- keeps the skeleton glued to ONE person.

WHY THIS EXISTS
---------------
MediaPipe Holistic only ever tracks a single person, but it does NOT guarantee
it is the SAME person frame to frame. If someone walks behind you, Holistic can
silently switch to them and your avatar suddenly puppets the wrong body.

We cannot ask Holistic "give me all the people" (that is single-person by
design), so instead we verify the person it DID give us:

    * We remember a "signature" of the locked subject:
         - center : midpoint between the shoulders, in normalised 0..1 frame coords
         - width  : shoulder-to-shoulder distance, also normalised
                    (this is a proxy for "how far from the camera they are")

    * Each frame we compute the same signature for whoever Holistic returned.
      A real human moves a SMALL amount between two frames (~1/30 s), so:
         - small change  -> same person   -> ACCEPT, and gently update the
                                             signature so the lock follows you
         - big jump      -> different body-> REJECT, hold your last pose

That is the whole idea: continuity of position + size. No extra ML model, no
extra CPU cost, and it works with the Holistic pipeline you already have.

LIMITS (be honest about these in the viva)
------------------------------------------
* If a second person stands in almost exactly your position at your distance,
  the signature matches and the lock can be fooled. True identity matching
  would need a face-embedding model -- documented as future work.
* If the lock is lost for `relock_after_s` seconds (you left the frame), it
  re-locks onto whoever is present, otherwise it would stay stuck forever.
"""


class SubjectLock:
    def __init__(self,
                 max_jump=0.18,        # max allowed centre move per frame (fraction of frame)
                 max_scale_ratio=1.6,  # allowed change in shoulder width (distance proxy)
                 follow=0.25,          # how fast the stored signature follows you (0..1 EMA)
                 relock_after_s=1.5):  # re-lock if we have had no match this long
        self.max_jump = max_jump
        self.max_scale_ratio = max_scale_ratio
        self.follow = follow
        self.relock_after_s = relock_after_s

        self.center = None            # (x, y) normalised
        self.width = None             # normalised shoulder width
        self.last_match_t = -1e9
        self.locked = False
        self.last_reason = ""         # for the on-screen label

    # ---------------------------------------------------------------- helpers
    @staticmethod
    def signature(l_sh, r_sh):
        """Build (center, width) from the two shoulder landmarks (normalised x,y)."""
        cx = (l_sh[0] + r_sh[0]) * 0.5
        cy = (l_sh[1] + r_sh[1]) * 0.5
        dx = l_sh[0] - r_sh[0]
        dy = l_sh[1] - r_sh[1]
        width = (dx * dx + dy * dy) ** 0.5
        return (cx, cy), width

    def reset(self):
        self.center = self.width = None
        self.locked = False
        self.last_reason = "reset"

    def force_lock(self, l_sh, r_sh, now):
        """Explicitly (re)lock onto the person currently in frame."""
        self.center, self.width = self.signature(l_sh, r_sh)
        self.last_match_t = now
        self.locked = True
        self.last_reason = "locked"

    # ------------------------------------------------------------------ main
    def check(self, l_sh, r_sh, now):
        """
        Returns True if this detection is our locked subject (and updates the
        signature), False if it looks like a different person.
        """
        center, width = self.signature(l_sh, r_sh)

        # nothing locked yet, or we lost the subject long enough to give up ->
        # adopt whoever is in front of us now.
        if not self.locked or (now - self.last_match_t) > self.relock_after_s:
            self.force_lock(l_sh, r_sh, now)
            return True

        # how far did the torso centre move since last accepted frame?
        dx = center[0] - self.center[0]
        dy = center[1] - self.center[1]
        jump = (dx * dx + dy * dy) ** 0.5

        # how much did their apparent size change? (walking past = different distance)
        if self.width > 1e-6:
            ratio = width / self.width
        else:
            ratio = 1.0
        scale_bad = ratio > self.max_scale_ratio or ratio < (1.0 / self.max_scale_ratio)

        if jump > self.max_jump or scale_bad:
            self.last_reason = ("jump %.2f" % jump) if jump > self.max_jump else ("scale %.2f" % ratio)
            return False   # someone else -> caller should HOLD the last pose

        # accepted: let the stored signature drift toward the new one so the
        # lock follows you naturally as you move around.
        f = self.follow
        self.center = (self.center[0] + f * dx, self.center[1] + f * dy)
        self.width = self.width + f * (width - self.width)
        self.last_match_t = now
        self.last_reason = "tracking"
        return True
