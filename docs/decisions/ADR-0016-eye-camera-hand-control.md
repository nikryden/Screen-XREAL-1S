# ADR-0016: XREAL Eye camera feed and hand control

- **Status:** Accepted (user, 2026-10-29)
- **Date:** 2026-10-29

## Context
The user has the XREAL Eye on the 1S and wants a virtual keyboard clicked by hand tracking, plus the other camera uses suggested on 2026-10-29 (passthrough, lean tracking, drift correction). The glasses stream an 8-bit grayscale 512×378 feed on TCP 52997 without any vendor software — 60 fps while the glasses' Gesture Control is on, 15 fps while it is off (verified 2026-10-29) — and MediaPipe's hand model finds the hand in 96–100 % of frames once the image is blurred (`docs/findings/xreal-eye-camera.md`). One camera gives no reliable depth. The glasses have their own Gesture Control (off by default), which would compete with ours. The XREAL SDK camera API is Unity/Android only and has no license (ADR-0006).

## Decision
We read the Eye feed ourselves on port 52997 and run hand tracking in-process with MediaPipe's hand models (Apache-2.0) converted to ONNX and executed by ONNX Runtime (MIT; DirectML when available, CPU otherwise). Hands drive Windows through `SendInput` like head look (ADR-0011): the pinch point moves the pointer and a pinch clicks; a virtual keyboard is clicked the same way.

- **Feed:** `EyeCameraClient` in `Device.XrealOne` (framer shared with the IMU port's shape); `.xrcam` recordings for tests; `xrs camera …`.
- **Frame rate (user, 2026-10-29):** hand control is built for **15 fps with the glasses' Gesture Control off** (no double clicks from the glasses); the pipeline processes every frame it gets and leans on the One Euro filter and short prediction to hide the 67 ms interval. Getting 60 fps with Gesture Control off is researched later (ROADMAP M9 E10); Gesture Control on is **no** fallback: on 2026-10-31 it stopped our feed instead of raising it to 60 fps (`xreal-eye-camera.md`).
- **Pipeline:** 3×3 blur → palm detection (only when no hand is tracked) → 21 landmarks → One Euro filter → gesture state machine (pinch with hysteresis 0.35 / 0.6 and a minimum hold) → `HandControlEngine`. Processes up to 30 fps (every second frame at 60 fps, every frame at 15 fps).
- **Hand tracking uses the grayscale feed only**, never the colour camera (the colour camera is researched separately for other uses, ROADMAP M9 E9).
- **Click = pinch, not air poke** (no depth with one camera).
- **Mapping camera → screen:** a 5-point calibration per user (point at targets in the glasses), stored in settings; the camera is rigid with the displays.
- **Keyboard:** first the Windows on-screen keyboard (`osk.exe`) clicked by hand control; then our own no-activate overlay keyboard (large keys, hover highlight) on the glasses display.
- **Keyboard languages:** each layout is a data file (`Keyboards/<culture>.json`: rows, keys, Shift/AltGr levels, dead keys), so a new language is a new file, not code. **Swedish (`sv-SE`) and English (`en-US`) ship first.** Characters are sent as Unicode (`KEYEVENTF_UNICODE`), so what you click is what you get whatever the active Windows layout is; a globe key and a setting switch layouts, default = the Windows input language if a layout for it exists, else English.
- **Safety and privacy:** hand control and every camera feature are **off by default**; Ctrl+Alt+J toggles hand control, a visible indicator shows while the camera is read; no frames leave the PC or are stored unless the user records; real mouse/keyboard input pauses hand control; the app tells the user to keep the glasses' own Gesture Control off.
- The camera feed and hand events are exposed in the SDK and local API later, behind the same opt-in.

### Update 2026-11-28: colour camera
On firmware 2.1.0 the grayscale feed on 52997 sends nothing [verified-hw]. Hand control now uses the **colour camera** by default: our control client sends `0x2781` (start) / `0x2782` (stop) on 52999, HEVC 1280×720 at ~30 fps arrives on 52995 (`XrealColourCameraSource`, `ColourVideoFramer`), and Windows Media Foundation decodes it; only the luma plane is used (`Vision.Video.HevcGrayDecoder`, Vortice.MediaFoundation). The grayscale feed stays selectable (`HandCameraKind`, `xrs … --camera grayscale`). Calibrations are tied to the camera size. Costs: the PC needs "HEVC Video Extensions" (Microsoft Store), the colour camera needs room light, and the camera now runs only after an explicit start command (stopped again when hand control stops). Never use the third-party route over port 50180 (shell commands that rewrite the glasses' startup files).

### Update 2026-12-02: hand outlines
Both hands can be drawn as **outlines at the pointer**, not over the real hand: hand control's calibration moves the pointer several screen pixels per camera pixel (≈ 3–8), so an outline cannot sit on the real hand and on the pointer at once; the user chose "at the pointer" (2026-12-02). The pointer hand's index knuckle is drawn at the pointer; all hands share one scale (palm of 9 % of the target-area height for a hand of average size in the frame), and the other hand keeps its camera offset from the pointer hand: at that scale up to 2 hand sizes apart (hands that touch are drawn touching), the distance beyond that at the pointer's gain (each hand reaches the whole area). Placing the other hand by the calibration put touching hands ~10 cm apart; placing it only at the shape scale made it vanish after a short move, because the real hand left the camera first (user, 2026-12-02, [verified-hw]). The outlines keep the calibration's direction. Drawn in click-through, never-activated, per-pixel-alpha top-most windows over the target area (one per hand, sized to the hand), so the glasses show them in every case where hand control works (glasses monitor; Glasses anchor screens by capture). The tracker follows up to two hands only while outlines are on (the first one moves the pointer; the palm detector looks for the second every 3rd frame). Gestures (open, point, pinch, fist) come from joint distances, not a model. "Show hands only" runs the same pipeline with the pointer output off. Left/right is MediaPipe's handedness used as it is (the Eye sees the back of the hand, which has the shape the model expects from a mirrored palm) — L/R labels and the four gestures correct on the glasses [verified-hw] 2026-12-02.

### Update 2026-12-02: latency and the graphics card
- **Newest frame only:** every colour-camera message is still decoded (HEVC needs them all), but hand tracking takes only the newest decoded frame (`HandCamera.LatestAsync`). Before, a 120-message queue filled whenever tracking took longer than a frame, and the hand lagged 1–2 s after fast moves [verified-hw] 2026-12-02 (user).
- **Weak hands:** a hand followed for ≥ 3 frames is kept down to presence 0.05 for up to 30 frames = 1 s (`HandResult.Weak`, e.g. turned on its side; 0.1 / 15 frames still lost it, user 2026-12-03); the pointer pauses on it (no clicks), the outline is drawn at half strength, a lost hand fades out over 0.3 s.
- **Graphics card:** the hand models run on ONNX Runtime's DirectML build (`Microsoft.ML.OnnxRuntime.DirectML`, newest 1.24.4 instead of the CPU package 1.31.1), falling back to the CPU when no DirectX 12 card works. Measured [verified-local] 2026-12-02 (RTX 5060 Ti vs i5-12400F, 2 threads): palm 8.0 → 0.9 ms, landmarks 4.6 → 0.7 ms, CPU time per landmark run 10.5 → 0.3 ms, outputs equal to 1e-4 px. The app drops Windows ML's `onnxruntime.dll` (Windows App SDK) from its payload so ours is used. With the models on the card, the user still saw 12–33 ms per frame (2026-12-03): the app was a **Debug** build, where .NET does not optimize the per-pixel loops (blur 6.2 ms Debug vs 0.4 ms optimized). `XrealScreen.Vision` is therefore always built optimized, and the blur uses SIMD integer sums (exactly equal to the float version; 2.0 → 0.4 ms optimized). On the graphics card the tracker looks for a missing hand every frame (CPU: every 3rd), and each hand's next region leads by half its last movement (at most a quarter region) so fast hands stay inside it. The Hands page shows the time split (picture / find / follow / slowest).

## Consequences
- + Works on Windows with no XREAL software; one model stack for keyboard, pointer and later gestures.
- + Reuses the head-look input path, settings and hotkey patterns.
- − ONNX conversion and the MediaPipe pre/post-processing (anchors, ROI from landmarks) must be ported to C# with attribution (THIRD-PARTY-NOTICES, SOURCES).
- − Arm fatigue and ~5–10 words per minute: the keyboard is for short input, not a replacement.
- − At 15 fps a pinch must last ≥ 2 frames (~130 ms) to be seen reliably, and the pointer lags more than at 60 fps.
- − `SendInput` cannot reach elevated windows (same as head look).
- − The camera is not a Windows camera device: no OS privacy switch or indicator, so ours is mandatory; website privacy policy and Store listing need updating before release.
- Follow-up: metadata port 52996 may carry the glasses' own 6DoF pose (M9 E1), which would decide how lean tracking is built.

## Alternatives
- Colour (RGB) camera for hand tracking — not exposed without unknown RPCs, 30 fps and compressed (more latency) vs 60 fps raw grayscale, model input is 224 px anyway, extra power/heat; grayscale already finds the hand in 96–100 % of frames.
- Turn the glasses' Gesture Control on just to get 60 fps — its own pinch may click at the same time as ours, and on 2026-10-31 it stopped our feed (0 frames) instead of giving 60 fps; rejected.
- Glasses' built-in Gesture Control — no keyboard, no API, made for phones, cannot be tuned; it would also double-click with ours.
- XREAL SDK camera API — Unity/Android only, no license.
- Python + MediaPipe sidecar process — easiest prototype (used for the 2026-10-29 test) but ships a Python runtime and is hard to package.
- Air poke / tap on the desk — needs depth; unreliable with one camera.
- OpenCV via Emgu CV — GPL/commercial; OpenCvSharp (Apache-2.0) only if we need more than a blur.
