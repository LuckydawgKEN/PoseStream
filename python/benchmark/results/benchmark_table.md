### Performance

| Condition | FPS | End-to-end latency (ms) | Transport (ms) |
|---|---|---|---|
| near_keyboard | 12.3 | 94 | 12.9 |

### Landmark confidence (0-1, mean)

| Condition | Shoulder | Elbow | Wrist | Hip | Knee | Ankle | Toe |
|---|---|---|---|---|---|---|---|
| near_keyboard | 0.98 | 0.38 | 0.33 | 0.05 | 0.04 | 0.01 | 0.02 |

*Confidence below ~0.5 means MediaPipe is extrapolating rather than observing that joint.*
