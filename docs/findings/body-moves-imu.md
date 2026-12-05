# Body moves from the glasses IMU (M10 G0)

Recordings 2026-12-05, XREAL 1S, software 2.1.0, `tools/Record-ImuMoves.ps1` (spoken prompts, labels with wall-clock times) → `artifacts/imu/g0/` (not in git: 93 MB / 63 MB `.xrcap`). Standing: 10× each step direction + return step, 5× crouch / stand up, hop, double nod, walk in place slow 20 s / fast 15 s, 1 min free look. Seated: 10× lean forward / back / left / right + upright, 5× double nod, 1 min free look. 462,839 and 333,977 IMU samples, 1000 Hz, none dropped [verified-hw].

Method (first pass, scratchpad script): gravity in the head frame tracked by a gyro-propagated low-pass (τ 0.5 s), linear acceleration split into horizontal forward / left and vertical, displacement over a 1.6 s window with the velocity detrended to end at rest; the strongest window inside each prompt.

| Move | Displacement on its axis (mean ± sd) | Free look, same window (max) | [verified-hw] |
|---|---|---|---|
| Step left / right | 0.29 ± 0.09 / 0.26 ± 0.17 m sideways | 0.19 m | separable |
| Step forward / back | 0.14 ± 0.14 / 0.17 ± 0.11 m | 0.16 m | overlaps; double nod gives 0.23 m "forward" |
| Crouch / stand up | 0.23 ± 0.27 / 0.28 ± 0.04 m vertical | 0.15 m | separable |
| Walk in place fast / slow | vertical RMS 4.4 / 0.47 m/s² (2.9 / 3.4 Hz) | 0.23 median, 0.49 max | fast clear, slow overlaps |
| Seated lean forward | 0.27 ± 0.10 m forward + 0.23 m up | 0.16 m | looks like a double nod |
| Seated lean left / right | 0.19 ± 0.14 / 0.18 ± 0.17 m sideways | 0.14 m | weak |
| Seated lean back | 0.06 ± 0.18 m | — | not seen |

- The accelerometer sign is the opposite of the kinematic direction in this pipeline (every move came out mirrored, consistently) [verified-hw]; the detector must flip it.
- A plain sliding threshold on the displacement found 59/80 steps at 0.15 m but with 84 wrong-direction and 48 other false triggers: a step is not just a displacement (each step also has a deceleration phase and a vertical dip) [verified-hw].
- Seated leans mostly rotate the head; the IMU only sees a short translation [verified-hw]. Head **roll** (tilt) is unused by head look and may be a cleaner seated strafe [hypothesis].

**Decision for G2:** single steps, event-based: use the app's own orientation (`HeadTracker`, Madgwick) for gravity, detect the acceleration impulse of a step and integrate from just before it, reject windows with a fast pitch swing (nods). Walk in place (band-passed vertical bounce) for "keep running", as the fallback for forward. Seated: head roll for strafe, lean forward / back as events with the same detector [hypothesis until G2's replay tests].
