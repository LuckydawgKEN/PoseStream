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

Frames are DROPPED, never queued: a slow client just sees a lower frame rate.
Nothing here is allowed to block the capture loop, because the avatar's
smoothness is what the user actually judges.
"""

import socket
import struct
import threading

import cv2


class PreviewServer:
    def __init__(self, port=5007, width=480, quality=70):
        """width: frames are downscaled to this before encoding (0 = no resize).
        The app shows this in half a window, so full capture resolution would be
        wasted bandwidth and wasted JPEG encode time."""
        self.port = port
        self.width = width
        self.quality = quality
        self.frames_sent = 0

        self._conn = None
        self._lock = threading.Lock()
        self._running = True

        self._sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self._sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self._sock.bind(("127.0.0.1", port))
        self._sock.listen(1)
        threading.Thread(target=self._accept_loop, daemon=True).start()

    # ------------------------------------------------------------------ accept
    def _accept_loop(self):
        while self._running:
            try:
                conn, _ = self._sock.accept()
            except OSError:
                return                      # socket closed by close()
            conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            # One viewer at a time. A reconnecting app replaces the old socket
            # rather than piling up half-dead ones.
            with self._lock:
                old, self._conn = self._conn, conn
            _shut(old)

    @property
    def connected(self):
        with self._lock:
            return self._conn is not None

    # -------------------------------------------------------------------- send
    def send(self, frame):
        """Encode and ship one frame. Silent no-op when nothing is watching, so
        running the vision process without the app costs nothing."""
        with self._lock:
            conn = self._conn
        if conn is None:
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
        try:
            conn.sendall(struct.pack(">I", len(data)) + data)
            self.frames_sent += 1
        except OSError:
            # Viewer went away (app closed, or it crashed). Drop the socket and
            # keep streaming pose data regardless -- the preview is cosmetic and
            # must never take the tracking down with it.
            with self._lock:
                if self._conn is conn:
                    self._conn = None
            _shut(conn)

    # ------------------------------------------------------------------- close
    def close(self):
        self._running = False
        with self._lock:
            conn, self._conn = self._conn, None
        _shut(conn)
        _shut(self._sock)


def _shut(sock):
    if sock is None:
        return
    try:
        sock.close()
    except OSError:
        pass
