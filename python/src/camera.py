"""
Camera selection helper -- picks cameras BY NAME via the DirectShow backend, so
"Iriun" is always the real Iriun device (OpenCV's default MSMF backend numbers
devices inconsistently, which is why a bare index sometimes opened the wrong
camera).

Menu is 1-based and shows real device names, e.g.:
    1) Integrated Webcam       (laptop)
    2) Iriun Webcam            (phone)  <- default when present

Pass the cam number on the command line to skip the prompt:
    python src\\pose_sender.py 1     # laptop
    python src\\pose_sender.py 2     # Iriun
"""
import sys
import time

import cv2

try:
    from pygrabber.dshow_graph import FilterGraph
except Exception:
    FilterGraph = None


def _dshow_devices():
    """[(index, name), ...] in DirectShow order, or None if pygrabber missing."""
    if FilterGraph is None:
        return None
    try:
        return list(enumerate(FilterGraph().get_input_devices()))
    except Exception:
        return None


def _default_n(devices):
    for n, (_idx, name) in enumerate(devices, start=1):   # prefer Iriun by name
        if "iriun" in name.lower():
            return n
    return len(devices)                                   # else the last (external) one


def choose(preferred=None):
    """Return (opencv_index, backend_flag). backend_flag is CAP_DSHOW when we
    selected by name, else None (use OpenCV's default)."""
    devices = _dshow_devices()

    # ---------- name-based path (reliable) ----------
    if devices:
        if preferred is not None:
            if 1 <= preferred <= len(devices):
                idx, name = devices[preferred - 1]
                print(f"Using cam {preferred}: {name}")
                return idx, cv2.CAP_DSHOW
            print(f"cam {preferred} not available.")
        if len(devices) == 1:
            idx, name = devices[0]
            print(f"Only one camera -> cam 1: {name}")
            return idx, cv2.CAP_DSHOW

        dn = _default_n(devices)
        print("Cameras:")
        for n, (_idx, name) in enumerate(devices, start=1):
            print(f"  {n}) {name}" + ("   <- default" if n == dn else ""))

        # A packaged app has no console to type into. Only prompt when there is
        # a real interactive stdin; otherwise take the default silently instead
        # of blocking forever on input() that nobody can answer.
        interactive = False
        try:
            interactive = bool(sys.stdin) and sys.stdin.isatty()
        except Exception:
            interactive = False
        if not interactive:
            idx, name = devices[dn - 1]
            print(f"Non-interactive: using default cam {dn}: {name}")
            return idx, cv2.CAP_DSHOW

        try:
            ans = input(f"Which camera? (Enter = {dn}): ").strip()
        except (EOFError, OSError):
            ans = ""
        n = dn
        if ans:
            try:
                v = int(ans)
                if 1 <= v <= len(devices):
                    n = v
                else:
                    print(f"cam {v} not in list; using {dn}.")
            except ValueError:
                print(f"'{ans}' is not a number; using {dn}.")
        idx, name = devices[n - 1]
        print(f"Using cam {n}: {name}")
        return idx, cv2.CAP_DSHOW

    # ---------- fallback: no device names (pygrabber unavailable) ----------
    def works(i):
        c = cv2.VideoCapture(i); ok = c.isOpened()
        if ok:
            ok, _ = c.read()
        c.release(); return bool(ok)
    if preferred is not None:
        return max(preferred - 1, 0), None      # 1-based -> opencv index
    for i in range(1, 6):                        # prefer an external cam
        if works(i):
            return i, None
    return 0, None


def open_camera(preferred=None, width=1280, height=720):
    """Return (cap, opencv_index). Sets 720p BEFORE the first read (Windows-safe)."""
    index, backend = choose(preferred)
    cap = cv2.VideoCapture(index, backend) if backend is not None else cv2.VideoCapture(index)
    cap.set(cv2.CAP_PROP_FRAME_WIDTH, width)
    cap.set(cv2.CAP_PROP_FRAME_HEIGHT, height)
    try:
        cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)   # keep only the freshest frame -> less lag
    except Exception:
        pass
    return cap, index


# --------------------------------------------------------------------------
# Threaded frame grabber.
#
# WHY: profiling showed cap.read() blocks ~29 ms waiting for the next camera
# frame, and MediaPipe then spends ~31 ms inferring -- sequentially. While we
# infer, the camera is producing frames we never collect, so we pay both costs
# every loop (~64 ms -> ~15 fps).
#
# Running the grab in its own thread overlaps the two: the loop always takes
# the FRESHEST frame and only pays inference time (~31 ms -> ~30 fps). It also
# cuts latency, because we never process a stale queued frame.
# --------------------------------------------------------------------------
class FrameGrabber:
    def __init__(self, cap):
        import threading
        self.cap = cap
        self._lock = threading.Lock()
        self._frame = None
        self._running = True
        self._alive = True
        self._fail = 0
        self._seq = 0
        self._t = threading.Thread(target=self._loop, daemon=True)
        self._t.start()
        # Block until the first frame lands, so callers that treat a failed
        # read as "camera died" don't bail out during warm-up.
        import time as _time
        _deadline = _time.time() + 5.0
        while _time.time() < _deadline:
            with self._lock:
                if self._frame is not None:
                    return
            _time.sleep(0.01)

    MAX_FAILS = 60          # ~2 s of failed reads => the camera is really gone

    def _loop(self):
        while self._running:
            ok, f = self.cap.read()
            if not ok:
                # Never spin here: a disconnected camera fails INSTANTLY, which
                # used to peg a CPU core. And latch the failure, because read()
                # otherwise keeps handing back the last good frame forever, so
                # the caller can never tell that the camera died.
                self._fail += 1
                if self._fail >= self.MAX_FAILS:
                    with self._lock:
                        self._alive = False
                    print("camera stopped delivering frames "
                          "- unplugged or disconnected; shutting down")
                    return
                time.sleep(0.03)
                continue
            self._fail = 0
            with self._lock:
                self._frame = f
                self._seq += 1

    def read(self):
        """Newest frame, or (False, None) if none arrived or the camera died."""
        with self._lock:
            if self._frame is None or not self._alive:
                return False, None
            return True, self._frame.copy()

    @property
    def seq(self):
        with self._lock:
            return self._seq

    def release(self):
        self._running = False
        try:
            self._t.join(timeout=0.5)
        except Exception:
            pass
        self.cap.release()
