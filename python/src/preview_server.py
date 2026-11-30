"""
Serves the annotated preview frames to the Unity app, so the app can show the
camera view and the avatar side by side in one window.

WHY THE FRAMES COME FROM HERE
    A webcam can only be opened by one process at a time, so Unity cannot take
    its own WebCamTexture while this process holds the camera. The frames have
    to be handed over. That is a bonus rather than a cost: we already draw the
    skeleton, the subject-lock state and the hand overlays onto these frames,
    so Unity gets the whole tracking visualisation for free.

WHY PYTHON LISTENS AND UNITY CONNECTS
    The other way round would mean Unity binding a socket. A leaked Unity
    socket on :5005 has already cost this project a long debugging session, so
    the app only ever makes outbound connections. Unity can retry the connect
    until this process is up, which also makes start-up ordering a non-issue.

WIRE FORMAT  (repeated, no handshake)
    [4-byte big-endian length][JPEG bytes]

WHY THERE IS A SENDER THREAD
    The preview must never slow the tracking down. An earlier version called
    sendall() straight from the capture loop, which looks fine on localhost but
    is a stall waiting to happen: TCP applies backpressure, so if the app stops
    draining the socket -- minimised, hitching, sitting at a breakpoint -- the
    send blocks, the capture loop blocks behind it, and the avatar freezes. The
    preview would have taken the tracking down with it.

    So the capture loop only ever encodes a frame and drops it into a ONE-SLOT
    buffer, which cannot block. A separate thread does the blocking write. When
    the app is slower than the camera, the slot is overwritten and the older
    frame is genuinely discarded -- a slow viewer loses frame rate and nothing
    else. `frames_dropped` counts those.

    Note that a timeout on sendall alone would NOT be a fix: a write that times
    out part-way through a frame leaves the stream desynchronised, and the
    receiver then reads a garbage length. A timeout is still set, but it drops
    the whole CONNECTION rather than trying to resume mid-frame.
"""

import socket
import struct
import threading
from collections import deque

import cv2


class PreviewServer:
    def __init__(self, port=5007, width=480, quality=70, send_timeout=2.0):
        """width: frames are downscaled to this before encoding (0 = no resize).
        The app shows this in half a window, so full capture resolution would be
        wasted bandwidth and wasted JPEG encode time."""
        self.port = port
        self.width = width
        self.quality = quality
        self.send_timeout = send_timeout

        self.frames_sent = 0
        self.frames_dropped = 0

        self._conn = None
        self._slot = None                  # newest encoded frame awaiting send
        self._commands = deque(maxlen=16)  # one-line commands from the app
        self._lock = threading.Lock()
        self._wake = threading.Event()
        self._running = True

        self._sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self._sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self._sock.bind(("127.0.0.1", port))
        self._sock.listen(1)

        threading.Thread(target=self._accept_loop, daemon=True).start()
        threading.Thread(target=self._send_loop, daemon=True).start()

    # ------------------------------------------------------------------ accept
    def _accept_loop(self):
        while self._running:
            try:
                conn, _ = self._sock.accept()
            except OSError:
                return                      # socket closed by close()
            conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            # Bounded so a peer that stops reading without closing cannot wedge
            # the sender thread forever.
            conn.settimeout(self.send_timeout)
            # One viewer at a time. A reconnecting app replaces the old socket
            # rather than piling up half-dead ones.
            with self._lock:
                old, self._conn = self._conn, conn
                self._slot = None           # stale frame, and framing is per-connection
            _shut(old)
            threading.Thread(target=self._read_loop, args=(conn,), daemon=True).start()

    # ---------------------------------------------------------------- commands
    def _read_loop(self, conn):
        """Commands from the app, one per line ("relock" + newline). The app hides
        the OpenCV window, which is where the keyboard shortcuts used to live, so
        it asks for things over this same socket instead of a new port."""
        buf = b""
        while self._running:
            try:
                chunk = conn.recv(256)
            except socket.timeout:
                continue                    # the send timeout also applies to recv
            except OSError:
                return                      # connection closed or replaced
            if not chunk:
                return
            buf += chunk
            while b"\n" in buf:
                line, buf = buf.split(b"\n", 1)
                cmd = line.decode("ascii", "ignore").strip().lower()
                if cmd:
                    with self._lock:
                        self._commands.append(cmd)
            if len(buf) > 1024:
                buf = b""                    # not our protocol; do not grow forever

    def poll_commands(self):
        """Commands received since the last call, oldest first."""
        with self._lock:
            out = list(self._commands)
            self._commands.clear()
        return out

    @property
    def connected(self):
        with self._lock:
            return self._conn is not None

    # -------------------------------------------------------------------- send
    def send(self, frame):
        """Encode one frame and leave it for the sender thread. Never touches the
        network, so it cannot block the capture loop. Silent no-op when nothing
        is watching, so running the vision process alone costs nothing."""
        with self._lock:
            if self._conn is None:
                return

        if self.width:
            h, w = frame.shape[:2]
            if w > self.width:
                scale = self.width / float(w)
                frame = cv2.resize(frame, (self.width, int(round(h * scale))),
                                   interpolation=cv2.INTER_AREA)

        ok, buf = cv2.imencode(".jpg", frame,
                               [int(cv2.IMWRITE_JPEG_QUALITY), self.quality])
        if not ok:
            return
        data = buf.tobytes()

        with self._lock:
            if self._slot is not None:
                # The viewer has not kept up. Newest frame wins: a late preview
                # frame is worthless, and queueing would add latency.
                self.frames_dropped += 1
            self._slot = data
        self._wake.set()

    # ------------------------------------------------------------ sender thread
    def _send_loop(self):
        while self._running:
            # Timed wait so close() is noticed even with no traffic.
            if not self._wake.wait(0.25):
                continue
            self._wake.clear()

            while self._running:
                with self._lock:
                    data, self._slot = self._slot, None
                    conn = self._conn
                if data is None or conn is None:
                    break
                try:
                    conn.sendall(struct.pack(">I", len(data)) + data)
                    self.frames_sent += 1
                except OSError:
                    # Viewer went away, or stopped reading long enough to time
                    # out. Either way this frame may be half-written, so the
                    # stream is no longer trustworthy: drop the connection and
                    # let the app reconnect. Tracking is unaffected.
                    with self._lock:
                        if self._conn is conn:
                            self._conn = None
                        self._slot = None
                    _shut(conn)
                    break

    # ------------------------------------------------------------------- close
    def close(self):
        self._running = False
        self._wake.set()                    # let the sender thread notice
        with self._lock:
            conn, self._conn = self._conn, None
            self._slot = None
        _shut(conn)
        _shut(self._sock)


def _shut(sock):
    if sock is None:
        return
    try:
        sock.close()
    except OSError:
        pass
