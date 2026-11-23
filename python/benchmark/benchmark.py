"""
benchmark.py -- measures the numbers the report needs.

Run this INSTEAD of Unity (close Unity first, or it will fight for port 5005).
It pretends to be the Unity end: it listens to exactly the same UDP stream and
measures what arrives.

    .venv\\Scripts\\python.exe benchmark\\benchmark.py            # 30 s run
    .venv\\Scripts\\python.exe benchmark\\benchmark.py 60 far     # 60 s, labelled "far"

The label is just a tag written into the CSV so you can compare conditions, e.g.
    ... benchmark\\benchmark.py 30 near_bright
    ... benchmark\\benchmark.py 30 far_bright
    ... benchmark\\benchmark.py 30 far_dim

WHAT IT MEASURES
  fps        packets actually arriving per second  -> substantiates "real-time"
  latency    TRANSPORT ONLY: now - packet timestamp, in ms. This is the
             filter+network leg, NOT glass-to-glass. The dominant cost is
             MediaPipe inference, which shows up as 1/FPS. The script prints an
             estimated end-to-end figure (1/FPS + transport) -- quote that one.
  confidence per-joint visibility 0..1             -> shows WHY tracking quality
             varies with framing, which is this project's real bottleneck

Writes benchmark/results/benchmark.csv (appends, so every run is kept for the report).
"""
import json
import os
import socket
import statistics
import sys
import time

PORT = 5005
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "results", "benchmark.csv")

DURATION = float(sys.argv[1]) if len(sys.argv) > 1 else 30.0
LABEL = sys.argv[2] if len(sys.argv) > 2 else "default"

# joints we care about, by MediaPipe index
JOINTS = {"shoulder": 11, "elbow": 13, "wrist": 15,
          "hip": 23, "knee": 25, "ankle": 27, "toe": 31}

sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
try:
    sock.bind(("0.0.0.0", PORT))
except OSError as e:
    sys.exit(f"Could not bind port {PORT}: {e}\nIs Unity still running? Close it first.")
sock.settimeout(1.0)

print(f"Measuring {DURATION:.0f}s  (label: {LABEL})  -- stand in frame and move normally")

lat, conf = [], {k: [] for k in JOINTS}
n = 0
t0 = time.time()
while time.time() - t0 < DURATION:
    try:
        data, _ = sock.recvfrom(65535)
    except socket.timeout:
        continue
    n += 1
    try:
        p = json.loads(data.decode("utf-8"))
    except Exception:
        continue

    # latency: the sender stamps time.time()*1000 just before sending
    if p.get("t"):
        lat.append(time.time() * 1000.0 - p["t"])

    pose = p.get("pose") or []
    if len(pose) >= 33:
        for name, idx in JOINTS.items():
            v = pose[idx].get("v")
            if v is not None:
                conf[name].append(v)
sock.close()

elapsed = time.time() - t0
fps = n / elapsed if elapsed else 0.0

if not n:
    sys.exit("No packets received. Is pose_sender.py running and are you in frame?")


def stats(xs):
    if not xs:
        return (0.0, 0.0, 0.0)
    xs = sorted(xs)
    return (statistics.mean(xs), xs[len(xs) // 2], xs[int(len(xs) * 0.95)])


lat_mean, lat_med, lat_p95 = stats(lat)

print(f"\n--- {LABEL} ---")
print(f"packets   {n} in {elapsed:.1f}s")
print(f"FPS       {fps:.1f}")
print(f"transport latency  mean {lat_mean:.1f} ms | median {lat_med:.1f} | p95 {lat_p95:.1f}")
print(f"capture+inference  ~{1000.0/fps:.0f} ms  (1/FPS -- MediaPipe dominates)")
print(f"EST. END-TO-END    ~{1000.0/fps + lat_mean:.0f} ms   <-- quote THIS, not transport alone")
print("confidence (mean):")
for name in JOINTS:
    xs = conf[name]
    print(f"   {name:9s} {statistics.mean(xs):.2f}" if xs else f"   {name:9s}   n/a")

os.makedirs(os.path.dirname(OUT), exist_ok=True)
new = not os.path.exists(OUT)
with open(OUT, "a", encoding="utf-8") as f:
    if new:
        f.write("label,seconds,packets,fps,transport_ms,transport_median_ms,transport_p95_ms,est_end_to_end_ms,"
                + ",".join(JOINTS) + "\n")
    f.write(f"{LABEL},{elapsed:.1f},{n},{fps:.2f},{lat_mean:.1f},{lat_med:.1f},{lat_p95:.1f},{1000.0/fps + lat_mean:.0f},"
            + ",".join(f"{statistics.mean(conf[k]):.3f}" if conf[k] else "" for k in JOINTS)
            + "\n")
print(f"\nappended to {os.path.normpath(OUT)}")
