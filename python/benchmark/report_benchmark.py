"""
report_benchmark.py -- turns benchmark/results/benchmark.csv into things you can
put in the report and on a slide.

    .venv\\Scripts\\python.exe benchmark\\report_benchmark.py

Outputs:
    benchmark/results/benchmark_table.md   markdown table -> paste into the report
    benchmark/results/benchmark_chart.png  two-panel chart -> results slide

Run benchmark.py a few times first, with a different label each time, e.g.
    python benchmark\\benchmark.py 30 near_bright
    python benchmark\\benchmark.py 30 far_bright
    python benchmark\\benchmark.py 30 far_dim
"""
import csv
import os
import sys

import matplotlib
matplotlib.use("Agg")           # no window, just write the file
import matplotlib.pyplot as plt

HERE = os.path.dirname(os.path.abspath(__file__))
CSV = os.path.join(HERE, "results", "benchmark.csv")
OUT_MD = os.path.join(HERE, "results", "benchmark_table.md")
OUT_PNG = os.path.join(HERE, "results", "benchmark_chart.png")

if not os.path.exists(CSV):
    sys.exit("No benchmark/results/benchmark.csv yet. Run benchmark.py first.")

rows = list(csv.DictReader(open(CSV, encoding="utf-8")))
if not rows:
    sys.exit("benchmark.csv is empty.")

# if a label was measured more than once, keep the most recent run
seen = {}
for r in rows:
    seen[r["label"]] = r
rows = list(seen.values())

JOINTS = ["shoulder", "elbow", "wrist", "hip", "knee", "ankle", "toe"]

# ---------------------------------------------------------------- markdown
with open(OUT_MD, "w", encoding="utf-8") as f:
    f.write("### Performance\n\n")
    f.write("| Condition | FPS | End-to-end latency (ms) | Transport (ms) |\n")
    f.write("|---|---|---|---|\n")
    for r in rows:
        f.write("| %s | %.1f | %s | %.1f |\n" % (
            r["label"], float(r["fps"]), r.get("est_end_to_end_ms", "?"),
            float(r["transport_ms"])))
    f.write("\n### Landmark confidence (0-1, mean)\n\n")
    f.write("| Condition | " + " | ".join(j.capitalize() for j in JOINTS) + " |\n")
    f.write("|---" * (len(JOINTS) + 1) + "|\n")
    for r in rows:
        cells = []
        for j in JOINTS:
            v = r.get(j, "")
            cells.append("%.2f" % float(v) if v else "-")
        f.write("| %s | %s |\n" % (r["label"], " | ".join(cells)))
    f.write("\n*Confidence below ~0.5 means MediaPipe is extrapolating rather "
            "than observing that joint.*\n")

# ---------------------------------------------------------------- chart
fig, (ax1, ax2) = plt.subplots(1, 2, figsize=(13, 4.6))

# left: confidence per joint, one line per condition
for r in rows:
    ys = []
    for j in JOINTS:
        v = r.get(j, "")
        ys.append(float(v) if v else 0.0)
    ax1.plot(JOINTS, ys, marker="o", label=r["label"])
ax1.axhline(0.5, ls="--", c="red", lw=1)
ax1.text(0.02, 0.52, "below this MediaPipe is guessing", color="red",
         fontsize=8, transform=ax1.get_yaxis_transform())
ax1.set_ylim(0, 1.05)
ax1.set_ylabel("mean confidence")
ax1.set_title("Landmark confidence by joint")
ax1.grid(alpha=0.3)
ax1.legend(fontsize=8)

# right: fps and end-to-end latency
labels = [r["label"] for r in rows]
fps = [float(r["fps"]) for r in rows]
e2e = [float(r.get("est_end_to_end_ms") or 0) for r in rows]
x = range(len(labels))
ax2.bar([i - 0.2 for i in x], fps, width=0.4, label="FPS")
ax2.bar([i + 0.2 for i in x], e2e, width=0.4, label="end-to-end latency (ms)")
ax2.set_xticks(list(x))
ax2.set_xticklabels(labels, rotation=15, ha="right", fontsize=8)
ax2.set_title("Throughput and latency")
ax2.grid(alpha=0.3, axis="y")
ax2.legend(fontsize=8)

plt.tight_layout()
plt.savefig(OUT_PNG, dpi=150)

print("wrote", os.path.normpath(OUT_MD))
print("wrote", os.path.normpath(OUT_PNG))
print("\nconditions in the data:", ", ".join(labels))
if len(rows) < 2:
    print("\nOnly one condition measured. Run benchmark.py at a few distances/"
          "lighting levels so the chart can actually compare something.")
