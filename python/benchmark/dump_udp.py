"""
Record the UDP pose stream to a file, one JSON packet per line.

    python benchmark/dump_udp.py out.jsonl [seconds]

Run it, then start pose_sender (e.g. with --video). Stops after `seconds`
(default 120) or 5 s of silence once packets have started. Used by Unity's
VerifyHands check to replay real hand data through the avatar driver.
"""
import socket
import sys
import time

out = sys.argv[1]
limit = float(sys.argv[2]) if len(sys.argv) > 2 else 120.0
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
s.bind(("127.0.0.1", 5005))
s.settimeout(1.0)
n, t0, last = 0, time.time(), None
with open(out, "w", encoding="utf-8") as f:
    while time.time() - t0 < limit:
        try:
            data, _ = s.recvfrom(65535)
        except socket.timeout:
            if last and time.time() - last > 5:
                break
            continue
        f.write(data.decode("utf-8") + "\n")
        n += 1
        last = time.time()
print(f"dumped {n} packets -> {out}")
