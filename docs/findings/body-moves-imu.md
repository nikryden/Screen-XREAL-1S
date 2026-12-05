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

- A plain sliding threshold on the displacement found 59/80 steps at 0.15 m but with 84 wrong-direction and 48 other false triggers: a step is not just a displacement (each step also has a deceleration phase and a vertical dip) [verified-hw].
- Seated leans mostly rotate the head; the IMU only sees a short translation [verified-hw]. Head **roll** (tilt) is unused by head look and may be a cleaner seated strafe [hypothesis].

## G2 detector on the same recordings [verified-hw replay]
`Core.Gaming.BodyMoveDetector` with the app's `HeadTracker` (world-frame acceleration minus a slow gravity estimate; the first-pass mirroring was an artefact of that script, the tracker path needs no sign flip). Replay: `xrs imu moves <file.xrcap>` (scores against `<file>.labels.csv`; thresholds as options; `--cut` writes test clips).

| Move | Right | False / wrong |
|---|---|---|
| Step forward / back | 16/20 / 20/20 | 0 |
| Step left / right | 18/20 / 17/20 | 0 |
| Crouch / stand up | 5/5 / 5/5 | 0 |
| Double nod, hop, slow walk in place, 1 min free look | — | 0 |
| Run in place | `WalkingInPlace` on while running, off when still | — |
| Seated leans (all) | 2/40 | 0 (78 rejected as head rotation) |

Rules that made it work: forward / back steps sway sideways up to 0.26 m (weight shift), so a side step needs ≥ 0.2 m sideways **and** < 35 % of that forward, otherwise only the forward part decides (≥ 0.12 m); reject when the head tilts faster than 28 °/s or turns faster than 45 °/s during the move (steps: ≤ 27 / ≤ 16); no moves for 2 s after start, and then only after the head was at rest (no half moves). A lower forward threshold (0.08 m) finds 20/20 forward steps but gives 2 false steps per minute of free look.

**Seated:** the head IMU cannot tell a lean from looking (leans are head rotation). Head roll (tilt) reaches 17–23° in seated side leans, but free look reached 29° too, so roll strafing needs a hold rule [hypothesis]. Seated movement goes to the user's choice in G3 (hand gesture, roll-and-hold, or keyboard).

## G3 decision time [verified-hw replay, 2026-12-05]
A step is decided at rest or at the window's end; the head rarely rests within 1.4 s, so the average decision came 1.58 s after the capture start (0.25 s before the trigger). Sweeps on the standing recording (`xrs imu moves`):

| Change | Steps F/B/L/R | Crouch / stand up | Avg decision |
|---|---|---|---|
| G2 default (1.4 s window) | 16/20/18/17 | 10/10 | 1.58 s |
| **1.0 s window for steps, 1.4 s when the vertical speed dominates (default now)** | 18/19/17/16 | 10/10 | 1.30 s |
| 0.9 s window | 16/19/15/11 | 10/10 | 1.22 s |
| Decide at the speed peak (no detrend) | 13/19/16/16 at best | 10/10 + 2 wrong | 0.93–1.10 s |
| Decide when speed < 35 % of peak | side steps 0–12/20 | — | 1.4 s |
| Rest at 0.6–0.8 m/s² instead of 0.35 | 11–17/20 back | 1–4/5 stand up | 1.34–1.44 s |

The detrended distance needs the whole step, including the stop. Below about 1.0 s, side steps collapse [verified-hw replay]. The 1.0 s window adds 3 side steps during slow walking in place (was 0); with one-step side steps (G3) those cost one short strafe.

## G2b: colour camera next to the IMU [verified-hw, 2026-12-05]
Recording `Record-ImuMoves.ps1 -Mode camera` (6× each seated lean, 40 s seated free look, 5× each step direction, 40 s standing free look; colour camera 1280×720 HEVC, 30.3 fps, 17 Mbit/s, 10,448 pictures, no gaps; 175 extra small messages = parameter sets, no picture). Method (scratchpad script, OpenCV 5): corners tracked frame to frame at 640×360, similarity fit with RANSAC (median 111 inliers), image shift minus the shift predicted from the gyro (fitted on free look; camera about 60 ms behind the IMU), zoom minus a rotation-only model; sums over 1.6 s windows.

| Move | Zoom (1.6 s) | Free look zoom p99 (seated / standing) |
|---|---|---|
| Step forward / back | +29 % / −29 % (sd 1) | 19 % / 36 % |
| Seated lean forward / back | +133 % (sd 88) / +18 % | 19 % |
| Seated lean left / right | +9 % / −4 % | 19 % |

- Removing rotation from the image shift works (free look 6.5 → 2.9 px per frame), but the zoom estimate still moves 19–36 % during free look (fast turns, blur, lens distortion), so neither leans nor steps separate from looking with this 2D method.
- Not pursued: real visual odometry (feature depth, essential matrix with the gyro as rotation prior) might, but it is a multi-step project [hypothesis] — ROADMAP "Later".
