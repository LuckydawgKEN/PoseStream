### Performance

| Condition | FPS | End-to-end latency (ms) | Transport (ms) |
|---|---|---|---|
| near_keyboard | 12.3 | 94 | 12.9 |
| res_640x360 | 9.2 | 117 | 7.5 |
| threaded_960x540 | 12.3 | 91 | 9.9 |
| split_handsvisible | 19.4 | 53 | 1.4 |
| B_split_hands | 18.7 | 55 | 1.4 |
| B_holistic_hands | 21.0 | 55 | 7.1 |
| C_split_handsup | 25.3 | 41 | 1.4 |
| C_holistic_handsup | 13.1 | 89 | 12.9 |

### Landmark confidence (0-1, mean)

| Condition | Shoulder | Elbow | Wrist | Hip | Knee | Ankle | Toe |
|---|---|---|---|---|---|---|---|
| near_keyboard | 0.98 | 0.38 | 0.33 | 0.05 | 0.04 | 0.01 | 0.02 |
| res_640x360 | 0.92 | 0.35 | 0.15 | 0.01 | 0.05 | 0.02 | 0.03 |
| threaded_960x540 | 1.00 | 0.89 | 0.90 | 0.01 | 0.02 | 0.01 | 0.01 |
| split_handsvisible | 1.00 | 0.68 | 0.27 | 0.04 | 0.04 | 0.02 | 0.02 |
| B_split_hands | 0.99 | 0.51 | 0.24 | 0.12 | 0.09 | 0.02 | 0.03 |
| B_holistic_hands | 1.00 | 0.55 | 0.18 | 0.04 | 0.05 | 0.02 | 0.02 |
| C_split_handsup | 0.96 | 0.27 | 0.14 | 0.01 | 0.02 | 0.01 | 0.01 |
| C_holistic_handsup | 0.95 | 0.34 | 0.35 | 0.01 | 0.04 | 0.01 | 0.01 |

*Confidence below ~0.5 means MediaPipe is extrapolating rather than observing that joint.*
