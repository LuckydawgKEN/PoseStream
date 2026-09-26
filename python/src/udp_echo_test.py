"""
PoseStream - UDP echo test  (de-risk the pipe BEFORE opening Unity)
===================================================================
This tiny listener pretends to be Unity: it binds the same UDP port and
prints whatever pose_sender.py sends. If numbers scroll here, the Python
"eyes" + the UDP pipe both work -- so if Unity later shows nothing, we know
the bug is on the Unity side, not here. That's the whole point of testing
the seam first.

How to run (two terminals, both using the venv Python):
    Terminal A:  .venv\\Scripts\\python.exe src\\udp_echo_test.py
    Terminal B:  .venv\\Scripts\\python.exe src\\pose_sender.py
Stop with Ctrl+C.
"""

import socket
import json

UDP_IP   = "127.0.0.1"
UDP_PORT = 5005

sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.bind((UDP_IP, UDP_PORT))      # LISTEN here (sender only sends, we bind)
print(f"Listening on {UDP_IP}:{UDP_PORT} ... start pose_sender.py. Ctrl+C to stop.")

try:
    while True:
        data, _addr = sock.recvfrom(65535)          # wait for one UDP packet
        msg = json.loads(data.decode("utf-8"))       # bytes -> text -> dict
        n = len(msg["lm"])
        wrist = msg["lm"][16]                         # 16 = RIGHT_WRIST
        print(f"got {n:2d} landmarks | right wrist  "
              f"x={wrist['x']:+.2f} y={wrist['y']:+.2f} z={wrist['z']:+.2f}")
except KeyboardInterrupt:
    print("\nStopped.")
finally:
    sock.close()
