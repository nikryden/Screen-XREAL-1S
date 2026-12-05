# Roadmap

Risk-first. Each milestone ends with its exit criteria checked and `docs/STATUS.md` updated.

## M0 Bootstrap
Deliverables: solution skeleton, `global.json`, central package management, docs + ADRs + findings, subagents, skills, CLAUDE.md/AGENTS.md, GitHub Actions build+test.
- [x] `dotnet build` and `dotnet test` green locally (CI workflow added; first run on push)
- [x] WinUI 3 shell with Mica + NavigationView launches (2026-09-26)

## M1 Protocol spike (needs glasses)
Deliverables: `xrs` CLI (`probe`, `imu record/decode/live/replay`) - **done**; stream framer - **done**; raw capture `.xrcap` (replaces a separate Sniffer) - **done**; control-port client (recenter etc.) - moved to M4 (native mode needs it); real fixtures - **done**.
- [x] 1S NCM adapter + TCP 52998 confirmed (2026-09-26, fw 15.01.03.522)
- [x] IMU rate and units verified; sensor axes determined
- [x] Real fixtures committed (`tests/fixtures/*fw15.01.03.522*`) with regression tests

## M2 Display / VDD spike
Deliverables: CCD enumeration - **done**; EDID glasses identification - **done**; virtual monitor add/remove via virtual-display-rs (ADR-0008) - **done**; layout snapshot/restore (positions + resolutions, `%LOCALAPPDATA%\XrealScreen\topology-snapshot.json`) - **done**; borderless WGC capture - **done** (`XrealScreen.Render`, `xrs capture test`).
- [x] Virtual monitors at 1920×1080 (60/120 Hz), 2560×1080, 3840×1080, 1920×2160 (2026-09-26)
- [x] Monitors created, captured and removed cleanly; topology restored (2026-09-26)
- [x] Driver needs no admin at runtime; pipe protocol documented from source and verified

## M3 Render spike — done 2026-09-26
Deliverables: fullscreen swapchain on glasses output, captured monitor on pose-driven quad, latency stats.
- [x] 120 fps sustained (119.9 fps over 5 min, vblank-paced, ADR-0009)
- [x] < 20 ms pose→present (latch→present ≈ 0.2 ms; true motion-to-photon not measured yet)
- [x] No visible drift over 5 min (user, glasses test 2026-09-26)
- [x] Mouse usable on the virtual monitors (desktop order desk → virtual → glasses)

## M4 Native mode MVP — superseded by the glasses-anchor workspace (ADR-0010), done 2026-09-27
- [x] Glasses keep the image still (OSD Anchor); app splits the UltraWide image into 1–3 pixel-exact screens
- [x] Gap + aspect-preserving fill; preview; Apply button; auto-restart on UltraWide change
- [ ] Control port 52999 (glasses-side recenter / UltraWide switching from the app) — optional

## M5 Virtual workspace MVP — mostly done 2026-09-27
- [x] App: Start/Stop/Recenter, screen count, ultrawide, layout, distance (live), stabilizer presets, tracking axes, neck model
- [x] Settings persisted (`%LOCALAPPDATA%\XrealScreen\settings.json`)
- [x] Mouse usable (desktop order desk → virtual → glasses)
- [x] Comfort: Full mode with less lag — late latch, 20 ms prediction, gyro-speed stabilizer, nod rate gate (ADR-0009/0007 updates)
- [ ] Remove the DWM frame from the glasses path (ADR-0009 follow-up)

## M6 Background & service (in progress: crash-safe restore done)
Deliverables: tray, StartupTask, helper service + ACL'd pipe, crash-safe topology restore, sleep/resume + hot-plug state machines.
- [ ] Kill app mid-session → topology restored
- [ ] Sleep/resume and unplug/replug recover without restart

## M7 Packaging (phases 1 + 2 done 2026-09-27)
- [x] App icon + MSIX logos (`tools/branding/Make-Icons.ps1`)
- [x] Signed self-contained MSIX + install/uninstall scripts (`installer/`, ADR-0005 update)
- [x] Phase 2: build + sign virtual-display-rs 0.4 ourselves; installer installs it (`installer/driver/Build-Driver.ps1`, `Install-Driver.ps1`, ADR-0005)
- [x] MSI with FalkForge: unpackaged self-contained app, `xrs driver` installs the driver (`installer\Build-Msi.ps1`, ADR-0013) — install test on a PC pending
- [ ] Trusted signing certificate (or Store) for a public release; driver via EV + attestation signing; license list of the driver's Rust crates
- [ ] Clean-VM install test

## M8 Hardening
Deliverables: HDR tone-map, DPI, hybrid GPU, One/One Pro regression, accessibility, v1.0.
- [ ] Hybrid-GPU laptop works (VDD + glasses on same adapter)
- [ ] Accessibility pass
- [ ] v1.0 tagged

## M9 XREAL Eye camera & hand control (started 2026-10-29, ADR-0016)
Facts: `docs/findings/xreal-eye-camera.md`. Order: E0 → E1 → E2 → E3 → E4 (user priority: keyboard), then E10 (60 fps, user: must be investigated), then E5–E9. Every camera feature is off by default.

**Token log** (user request 2026-10-29): after each step, measure with `tools/Get-ClaudeTokenUsage.ps1 -Since <step start> -Until <step end>` and add a row. Cache read = earlier conversation re-read from the prompt cache (cheap); Input + Cache write = new input.

| Step | Date | Requests | Input + cache write | Cache read | Output |
|------|------|---------:|--------------------:|-----------:|-------:|
| Investigation + hand tests (before the plan) | 2026-10-29 | 45 | 94,977 | 3,957,178 | 42,598 |
| Plan: M9, ADR-0016, finding | 2026-10-29 | 19 | 34,195 | 2,669,863 | 19,255 |
| Colour camera research, E9 | 2026-10-29 | 22 | 42,284 | 3,842,015 | 20,127 |
| Firmware read over port 52999 | 2026-10-29 | 15 | 18,579 | 3,107,941 | 8,760 |
| Keyboard languages, firmware panel, calibration facts, token log | 2026-10-29 | 14 | 21,425 | 3,179,700 | 16,124 |
| E0 camera feed + glasses info (code, tests, CLI, app card, 5-min feed check) | 2026-10-29 | 40 | 80,070 | 11,709,060 | 48,082 |
| E0 frame-rate cause (Gesture Control), 15 fps decision, E10 plan (incl. context summary) | 2026-10-29 | 18 | 65,524 | 2,269,480 | 15,840 |
| XREAL SDK experimental package facts, RGB Blend Mode plan, handoff | 2026-10-29 | 20 | 44,577 | 2,208,479 | 14,855 |
| E10 read-only probe (control scan stopped at 0x2711, listen-only 52996/camera with Gesture Control on/off), SDK AXR facts | 2026-10-31 | 72 | 187,686 | 12,869,378 | 36,545 |
| XREAL SDK C#/Unity read as reference + E2 hand tracking (prototype, engine, tests, CLI, 3 live pinch tests) | 2026-10-31 | 103 | 227,536 | 35,296,450 | 119,671 |
| E3 hand control in xrs (engine, calibration, dwell, precision zone, 8 spoken target tests) | 2026-11-01 | 147 | 827,618 | 43,938,484 | 153,084 |
| Fork review (nielsver/XrealScreen): ideas, improvements vs downgrades, plan | 2026-11-28 | 26 | 103,984 | 2,542,170 | 16,626 |
| Control-port set commands (client, allow list, tests, `xrs device set`, docs); budget ≤ 35k new input / ≤ 25k output | 2026-11-28 | 14 | 27,322 | 2,159,683 | 16,023 |
| Control-port set verified on the 1S + Device page card for brightness and dimmer (until the commit); budget ≤ 30k / ≤ 20k | 2026-11-28 | 8 | 14,624 | 1,417,478 | 10,260 |
| Connect check + Send setup (`GlassesLink`, `GlassesPictureSetup`, tests, `xrs device check` / `setup`, Device page, docs); budget ≤ 60k / ≤ 40k | 2026-11-28 | 27 | 57,509 | 2,588,226 | 26,479 |
| Step B user test on the Device page (build, launch, two app closes checked, docs); budget ≤ 20k / ≤ 3k — **over: 37k / 5k**, the app closes were the user | 2026-11-28 | 18 | 37,503 | 1,046,953 | 5,433 |
| C1 XREAL One EDID 0x4101 in `GlassesCatalog` (+ test, SOURCES, fork review); budget ≤ 40k / ≤ 4k | 2026-11-28 | 5 | 6,970 | 381,258 | 2,085 |
| C2 capture by device name + retry (`CaptureInterop`, `WorkspaceEngine`, test, docs); budget ≤ 45k / ≤ 8k | 2026-11-28 | 7 | 24,849 | 677,288 | 6,436 |
| C3 windows back to the desk on stop + off-screen rescue (`DeskPlacement`, `WindowMover`, `DeskWindows`, engine, recovery, tests, docs); budget ≤ 70k / ≤ 15k | 2026-11-28 | 11 | 25,602 | 1,350,870 | 10,462 |
| C4 Ctrl+Alt+1…6 window to a screen, Ctrl+Alt+0 cursor to the desk (AltGr-safe hook, engine, app, tests, docs); budget ≤ 60k / ≤ 15k — output 82 % over (hook rewrite for AltGr); new input doubled by a cache re-write after the pause for the user's OK | 2026-11-28 | 24 | 162,366 | 2,105,350 | 27,253 |
| D Presenter Ctrl+Alt+R/Q/Plus/Minus on a left-Alt hook (AltGr-safe, 7 tests, docs); budget ≤ 40k / ≤ 8k — output 45 % over (hook + tests larger than planned) | 2026-11-28 | 10 | 24,910 | 984,785 | 11,597 |
| E3 app: Hands page, HandControlService, calibration moved from xrs to Host, tray + Ctrl+Alt+J, target area, 5 tests, docs; budget ≤ 250k / ≤ 60k — under budget | 2026-11-28 | 38 | 81,931 | 6,039,866 | 42,021 |
| E3 Eye on fw 2.1.0: diagnosis (feed silent), third-party facts, colour camera source + HEVC decode + hand control on it, 3 tests, docs; budget ≤ 300k / ≤ 80k — under budget | 2026-11-28 | 45 | 91,125 | 13,252,365 | 52,709 |
| Docs: README + website (en/sv) for screen hotkeys, Device page, hand control; 2 screenshots (serial blanked), privacy policy, FAQ; budget ≤ 150k / ≤ 40k — new input 153 % over: the resumed session re-cached the whole conversation (~300k) before any work; output under budget | 2026-11-29 | 32 | 379,247 | 11,970,156 | 21,947 |
| Docs: page screenshots in the Stage look (7 pages, serial blanked), README + website text; budget ≤ 60k / ≤ 15k — under budget | 2026-11-29 | 11 | 11,828 | 4,539,711 | 6,544 |
| Fix: UltraWide by the native mode (2048×1080 in 32:9 read as Off; Core/Host/App/engine, tests, docs); no budget set up front (user bug report) | 2026-11-28 | 19 | 25,345 | 2,526,989 | 13,213 |
| E11 hand outlines (tracker 2 hands, gestures, overlay, Hands page, CLI, 23 tests, desktop check, docs); no budget set up front (user feature request) | 2026-12-02 | 55 | 190,489 | 7,910,391 | 90,618 |
| E11 follow-ups from 3 glasses tries (gap, reach, newest frame, weak hands + fade, DirectML on the graphics card, 14 tests, docs); no budget set up front | 2026-12-02 | 58 | 102,298 | 15,689,149 | 71,066 |
| M10 plan update + G0 recordings/analysis + G1 input layer (budget G0+G1 100k / 45k) | 2026-12-05 | 48 | 60,618 | 9,268,469 | 47,074 |
| M10 G2 step detector (detector, `xrs imu moves`, tuning on G0, 5 clip fixtures, 5 tests; budget 80k / 35k, output 33 % over) | 2026-12-05 | 34 | 62,468 | 8,942,512 | 46,464 |
| M10 G2b camera feasibility (recording + optical-flow analysis; budget 40k / 15k, output 52 % over) | 2026-12-05 | 24 | 28,435 | 7,426,923 | 22,768 |
| M10 G3 body moves in head look + test-1 fixes (controller, engine, Games page, latency sweeps: peak-speed and early decisions lose forward steps; budget 60k / 25k, 85 % / 80 % over — the sweeps) | 2026-12-05 | 40 | 111,414 | 8,526,850 | 45,003 |

**E0 Camera feed foundation**
Built (2026-10-29, `feature/eye-camera-e0`): `EyeFrameFramer`, pooled `EyeFrame`, `XrealEyeCameraSource` (reconnect is left to the caller, like `XrealOneImuSource`) and `.xrcam` (`XrcamWriter`/`XrcamReader`) in `Device.XrealOne`; `xrs camera snapshot | record | live`; tests on synthetic frames (no real room images in the repo); **glasses info**: `ControlWire` + `XrealControlClient` (port 52999, read-only GETs) + `GlassesInfo`/`GlassesCalibration` → `xrs device info` and a **Glasses** card on the app's Device page (software + DSP version, serial number, cameras with field of view, calibration date) — **no update check**.
Open: the `15.1.03.603` part of the firmware (not on the control port; XREAL's sample shows `GetGlassesSystemVersion` — HID?); wait for "glasses ready" (control port answers, 10–40 s after plug-in) with retries instead of failing after 3 s, as XREAL's SDK does (`xreal-sdk-reference.md` §1) and an "Eye attached" indicator that does not read the camera.
- [x] Firmware shown in `xrs device info` matches https://www.xreal.com/ota/ for the parts we can read (software + DSP, 2026-10-29); app card built, not yet seen by the user
- [x] `xrs camera live` receives every frame the glasses send — 2026-10-29: 0 dropped frames over 5 min at 15 fps (Gesture Control off) and over 127 s at 60 fps (Gesture Control on); the rate follows the glasses' Gesture Control switch, not light. Decided (user): E2–E4 at 15 fps with Gesture Control off; 60 fps without it is E10
- [x] Framer tests: resync after garbage, byte-by-byte and split TCP reads, wrong length, stride < width (`EyeFrameFramerTests`); control wire + fake-server client tests (`ControlPortTests`); `.xrcam` round trip (`XrcamFileTests`)

**E1 Metadata port 52996 (glasses' own 6DoF?)**
2026-10-31 (Eye attached, Anchor off): 32-byte messages at 90 Hz, only a timestamp and a counter, no pose; same with Gesture Control on/off. Still to check: OSD Anchor on, head moved.
Deliverables: `xrs probe metadata --record`; recordings with Eye on/off, OSD Spatial Anchor on/off, head moved forward/back 20 cm; finding updated.
- [ ] Content of 52996 described, position present or ruled out

**E2 Hand tracking engine**
Built (2026-10-31, `feature/hand-tracking-e2`): `tools/Convert-HandModels.ps1` → `artifacts/models/hands`; `src/XrealScreen.Vision` (`HandTracker`, `PalmDecoder`, `HandRoi`, `ImageOps`, `OneEuroFilter`, `PinchDetector`; 26 tests); `xrs hands eval <xrcam> [--step 2] [--phases]` and `xrs hands live [--window]`. Measured on the 2026-10-29 recording (converted to .xrcam, kept private) at 15 fps — same as MediaPipe on the same frames: still 100 %, pinch 97.8 % (MediaPipe 98.3), near/far, low, look down 100 %, pointing 47 % (MediaPipe 42); 9.2 ms median / 11.9 ms p95 per frame (blur 1.9, landmarks 7.3, palm detector 8.4 when run).
Deliverables: `tools/Convert-HandModels.ps1` (MediaPipe hand landmarker → ONNX); `HandTracker` (blur → palm detection → landmarks → One Euro filter) on ONNX Runtime; `PinchDetector` (hysteresis 0.35/0.6 + minimum hold); landmark fixtures; `xrs hands live` (preview window with skeleton).
- [x] Same hand-found rates as the Python test (≥ 95 % raised/pinch) on a recorded `.xrcam` — still 100 %, pinch 97.8 % at 15 fps (2026-10-31)
- [ ] ≤ 15 ms per frame at 30 fps on the dev PC; latency camera → landmarks measured — time per frame met (9.2 ms median, 11.9 ms p95, Debug build); end-to-end latency still to measure live
- [x] Pinch and hand-found rates measured on a 15 fps recording (Gesture Control off), not only on 60 fps — `--step 2` of the 30 fps recording (2026-10-31)
- [x] Pinch detector: ≥ 95 % of pinches, ≤ 1 false click per minute with the hand idle in view — live test with the user 2026-10-31 (spoken count, `xrs hands live --log`): 11 of 11 pinches, 0 false clicks in an idle minute with close 0.25 / open 0.45 / 150 ms release delay (replayed from the frame log; the first live runs showed press–release chatter and a relaxed open hand at only 0.4–0.55, which the old 0.35 / 0.6 handled badly). One user, small sample: recheck in E3
- [ ] Hand lost for ~1 s during fast free movement (found 62–82 % in the idle minute): improve in E3 (e.g. run the palm detector while tracking is weak, keep the region a few frames)

**E3 Hand control (pointer + click)**
Built (2026-11-01, `feature/hand-tracking-e2`): `HandCalibration` (affine, 5-point least squares; rejects error > 0.1 or a screen corner within 25 px of the camera edge), `HandPointer` (index-base anchor, One Euro 0.5 Hz, precision zone 30 % gain below 0.15 screen/s with catch-up and ≤ 0.05 lag, click = pinch or dwell 1.2 s, 1 s repeat guard, pinch ignored while the hand moves > 0.2 screen/s, thumb+middle scroll), `Host.Hands.HandControlEngine` (camera reconnect, pause on real input, `SendInputPointer`), `HandCalibrationStore`; `xrs hands control | targets [--calibrate] [--click] [--wait-go] [--log]` with a target window (camera inset, skeleton, pinch meter, dwell ring, wait hints, global Esc). Calibration ignores pinches (dwell only).
Target tests with the user 2026-11-01 (all 10/10 hit, 40 px, 1920×1200 glasses monitor): misses 27 → 5 → 23 → 19 → 7 → 21 per run; median 4.7–20 s per target. Causes found: thumb hidden when aiming (pinch ratio of a relaxed hand 0.19–0.37, i.e. near "closed"), stray pinches while moving, dwell firing while adjusting beside the target, pointer jitter ±26 px at ~8 screen px per camera px, hand found only 40–85 % in the evening run (camera mean 65 vs 76 in the morning). The moving-pinch filter (last fix) is not yet tested on the glasses.
App part started 2026-11-28 (`feature/hands-page`): Hands page with on/off, calibrate, click mode, status; tray item; Ctrl+Alt+J; target area = glasses monitor or Glasses anchor screens. Missing: preview, sensitivity, left/right hand.
Deliverables: `HandControlEngine` (SendInput like head look); 5-point calibration; pinch = click, pinch-hold = drag, pinch-drag vertical = scroll; pauses on real mouse/keyboard input and after 3 s without a hand; Ctrl+Alt+J; app **Hands** page (on/off, calibrate, sensitivity, left/right hand, preview) + tray item; camera-in-use indicator; warning to keep the glasses' Gesture Control off.
- [ ] User can click 10 targets of 40 px on the glasses display, ≤ 1 miss — at 15 fps (Gesture Control off); if this fails, E10 (60 fps) moves before E4 — not met yet (best run 7 misses, 2026-11-01)
- [ ] Off = camera socket closed, 0 % CPU

**E4 Virtual keyboard**
Deliverables: phase a — open `osk.exe` on the glasses display from the Hands page; phase b — own no-activate overlay keyboard (large keys, hover highlight, pinch press, key repeat, Shift/AltGr/symbols, click sound), Ctrl+Alt+K to show/hide; **layouts as data files** (`Keyboards/<culture>.json`, schema + loader + tests) with **Swedish (`sv-SE`) and English (`en-US`) first**, globe key + setting to switch, default from the Windows input language; Unicode input so å ä ö work under any Windows layout; docs on adding a language.
- [ ] User types a 20-character sentence with ≤ 2 errors (target ≥ 5 words/min) — in Swedish (with å ä ö) and in English
- [ ] Focus stays in the target app while typing
- [ ] A third layout can be added by dropping in a JSON file (tested with a test layout)

**E5 Passthrough peek**
Deliverables: hotkey/tray shows the camera feed as a panel (top-most window on the glasses in Glasses anchor; texture in the scene in App head tracking), optional hand skeleton.
- [ ] Peek opens in < 200 ms and shows the keyboard/desk when looking down

**E6 Camera drift correction (App head tracking)**
Deliverables: visual yaw estimate from feature tracking fused with the gyro (ADR-0007 update); A/B in the glasses.
- [ ] Yaw drift over 10 min reduced vs gyro-only (measured)

**E7 Lean tracking / 6DoF for workspace and games**
Deliverables: position from 52996 if E1 found it, otherwise visual-inertial odometry research; lean-in parallax in App head tracking; opentrack UDP output on the Games page (ADR-0011 update).
- [ ] Lean 10 cm toward a screen → visible parallax; works in one sim via opentrack

**E8 SDK, local API, docs, privacy**
Deliverables: camera frames + hand events in `XrealScreen.Sdk` and the local API (opt-in, ADR-0012 update); docs/sdk pages + sample; website privacy policy and FAQ (EN + SV); Store notes; legal-security-reviewer pass before merge.
- [ ] Privacy policy states what the camera is used for and that nothing leaves the PC

**E9 Colour (RGB) camera — research, low priority, not for hand tracking**
The Eye's colour camera has no webcam interface; XREAL's SDK starts it with RPCs to the glasses' gRPC server (`docs/findings/xreal-eye-camera.md`). Hand tracking stays on the grayscale feed (ADR-0016).
Deliverables: decide the legal route first (black-box probing of our glasses vs. reading message definitions in the unlicensed SDK — legal-security-reviewer, ADR-0006); then `xrs camera rgb` (start, receive, decode, save a PNG); then uses in this order: colour peek (E5), **RGB camera Blend Mode** (user, 2026-10-29), first-person virtual webcam (Windows 11 virtual camera for Teams/Zoom/OBS), text/QR reading (Windows OCR), photo key.
**Blend Mode** — XREAL's SDK also blends on the **grayscale** cameras (`xreal-sdk-reference.md` §4), so a grayscale Blend Mode can be built before the colour route is solved (Eye feed + calibration intrinsics/extrinsics + head pose); colour replaces the background later. Blend Mode = mixed-reality output that combines the camera image with what the glasses show (our virtual screens), like XREAL's capture blend modes: **Blend** (screens drawn over the camera image, aligned with the camera calibration and head pose), **Camera only**, **Virtual only**, **Side by side**. Used for photos, video recording and the virtual webcam; picked in the app; off by default like every camera feature.
- [ ] Legal route decided and recorded
- [ ] One colour frame received on the PC and saved, resolution/format/rate recorded
- [ ] Colour peek or virtual webcam works with the user
- [ ] Blend Mode: a photo and a 30 s video in Blend, Camera only, Virtual only and Side by side; in Blend the virtual screens line up with where they appear in the glasses (checked by the user)

**E10 60 fps camera without the glasses' Gesture Control — research (user: must be investigated)**
The glasses send 15 fps while Gesture Control is off and 60 fps while it is on (`docs/findings/xreal-eye-camera.md`). Goal: 60 fps with Gesture Control off, so hand control is smooth and the glasses never react to the same pinch.
Deliverables: read-only first — **passive** comparison with Gesture Control on and off: the metadata stream (52996, with E1), the IMU/camera headers and the known control-port properties; check one-xr (MIT) for a matching command; record findings. A blind GET scan of the control port is **not** safe: GET on the unknown id 0x2711 stops the control service until a replug (2026-10-31, `xreal-one-protocol.md`), so only ids with a known meaning are sent. Lead (2026-10-29/31, `docs/findings/xreal-sdk-experimental.md`): XREAL's Windows SDK starts the grayscale camera by an RPC (`NRGrayscaleCameraStart`, no frame-rate setter) and has an "AXR" request family that most likely travels over the glasses' gRPC `Frames/StartStreaming` (port 50051), incl. a sensor stream request **with parameters** and a glasses CPU frequency mode. Field layouts are not readable without disassembly, and the same channel carries firmware writes → no guessing; learn the bytes by watching an XREAL program (route b/c, user approval + legal-security-reviewer first). Only then, with the user's approval and a recorded way back, try **one** SET that restores the original value after the test (first write to the glasses: legal-security-reviewer and ADR-0006 route decided first, no XREAL SDK code). If it works: `XrealEyeCameraSource` asks for 60 fps while hand control is on and restores the old value when it stops (ADR-0016 update).
- [ ] The setting behind the frame rate is found, or ruled out for the ports we can reach
- [ ] If found: 60 fps for 5 min with Gesture Control off, 0 dropped frames, and the glasses' own pinch does nothing
- [ ] The glasses are back to their original setting after the test and after an app crash (verified by reading it back)

**E11 Hand outlines in the glasses (user request 2026-12-02, ADR-0016 update)**
Built (2026-12-02, `feature/hand-outlines`): `HandTracker.MaxHands` (1–2, `ProcessHands`, `TrackId`, averaged handedness, `PalmDecoder.DecodeAll`, `HandRoi.SameHand`), `HandGestureClassifier` + `HandGestureFilter` (open / point / pinch / fist / relaxed), `Host.Hands.HandOutline` (`BuildAll`: pointer hand at the pointer, one shape scale; the other hand at its real offset up to 2 hand sizes, pointer gain beyond) + `HandOutlineRenderer` (white edge, faint fill, blue when pinching or holding the button, pinch dot, "R · Pinch" label) + `HandOverlay` (layered windows), `HandControlService.ShowHands` and `movePointer: false`; Hands page toggle "Draw both hands as outlines" (saved as `HandShowOutlines` in `app.json`) and button "Show hands only"; `xrs hands eval --hands 2`. [verified-local] overlay windows on the desktop (screenshot, 2.3 ms drawing per hand); 25 tests. Glasses tries (user, 2026-12-02): L/R and gestures right, 30 frames/s, 15–29 ms per frame with one or two hands; touching hands ~10 cm apart → shared scale; then the second hand vanished after a short move (real hand left the camera) → pointer gain beyond 2 hand sizes; re-try passed (touch + reach). Then: lag 1–2 s after fast moves and the hand lost when turned edge-on → newest frame only, weak hands kept 0.5 s + fade-out, hand models on the graphics card (DirectML; 8.0 → 0.9 ms palm, 4.6 → 0.7 ms landmarks). Re-try 2026-12-03: fast moves mostly OK (misses now and then), one hand still lost sometimes on its side, page said "graphics card" but 12–33 ms per frame (Debug build) → Vision always optimized + SIMD blur (picture 6.2 → 0.7 ms in Debug), weak hands 1 s / presence 0.05, region lead, search every frame on the card, time split on the page; then (user: the pointer sat in the middle of the hand, hard to click) the outline is drawn with the learned pinch spot at the pointer (`HandPinchSpot`). Speed re-try 2026-12-03: 3–12 ms per frame, 29–30 frames/s, a little choppy at times with two hands → far hand placed by the calibration, pointer holds and resumes through unsure frames; not yet re-tried.
- [ ] On the glasses: both hands drawn with the right L/R label and gesture, pointer hand on the pointer, ≥ 90 % of frames with both hands in a lit room
- [ ] Hand control with outlines on: target test not worse than without; CPU of two hands measured
- [ ] Toggle off = one hand tracked again and no overlay window left

## M10 Game controls from steps and hands (planned 2026-12-05, ADR-0017 Proposed)
Goal: in head look (Games page), real steps move the character and, with hand control on, hand gestures fight. Off by default; every trigger can be switched off; every held key is released on stop, focus loss, IMU stall, lost hand and Ctrl+Alt+H off. Needs E11 (two hands, L/R, gestures) merged first.

**Body (glasses IMU)** — user's rules, then ideas:

| Body move | Action (Skyrim default keys, verify in the game) |
|---|---|
| 1 step forward | move forward (hold W; Skyrim runs by default) |
| 2 steps forward (or a 2nd while moving) | sprint (W + sprint key) |
| 1 step back while moving | stop (release W) |
| 1 step back while standing | walk backward (hold S); next step back stops |
| 1 step left / right | strafe (hold A / D) until a step back to the middle |
| Seated: lean forward / back / left / right | the same as the steps (lean back upright = step back to the middle) |
| *Idea:* crouch (head drops > 20 cm) | sneak toggle (Ctrl) |
| *Idea:* hop (quick head rise) | jump (Space) |
| *Idea:* walk in place (head bob) | walk while bobbing, run when faster; fallback if single steps are too noisy, and needs no space |
| *Idea:* double nod | activate (E) |

**Hands (Eye camera, hand control on)** — "game hands" mode: the pointer does not move, gestures send keys and buttons:

| Gesture | Action |
|---|---|
| Left fist (hold), open | charge the left-hand spell, cast on open (hold / release left mouse button = left hand in Skyrim) |
| Right hand fast swing | attack with the right hand (right mouse button) |
| *Idea:* right fist held during the swing | power attack (hold the button) |
| Point + flick up / down | next / previous favourite (hotkeys 1–8, cycled by the app) |
| Open palm shown twice quickly | map (M) |
| *Idea:* both palms pushed forward | shout (Z) |
| *Idea:* pinch | activate: doors, loot, talk (E) |
| *Idea:* left open palm held up | block (hold left mouse button, with a shield or weapon in the left hand) |
| *Idea:* both fists, then open | draw / sheathe the weapon (R) and switch the app's combat mode |
| *Idea:* open palm swipe left / right | menu tabs / back (Tab) |

Combat mode is the app's own state (no game state is read): it changes with the draw/sheathe gesture; a hotkey resyncs it.

**Steps** — budget = new input / output tokens (ROADMAP token log); stop and ask at > 80 % over:

| Step | Work | Exit criterion | Budget |
|---|---|---|---|
| G0 | Record IMU (`xrs imu record`) with spoken prompts, standing (10× each step direction, crouch, hop, double nod, walk in place, 1 min free look) and seated (10× each lean, double nod, 1 min free look) | labelled `.xrimu` fixtures; decision single steps vs walk in place | 40k / 15k | **Done 2026-12-05:** side steps, crouch, fast walk in place separable; forward/back and seated leans need G2 (`docs/findings/body-moves-imu.md`).
| G1 | Input layer: scan-code keys + mouse buttons, press / release / hold / tap / toggle, focus check, release-all; JSON profile + Skyrim default | unit tests; Notepad test (keys only reach the focused window) | 60k / 30k | **Done 2026-12-05:** `Core.Gaming.GameProfile`/`GameInput`, `Sdk.GameInputInjector` + `ForegroundProgram`, 15 tests; live check moves to G3.
| G2 | `StepDetector` on the recordings (gravity-free world-frame acceleration from the tracker) + `xrs imu steps` live view | replay tests: ≥ 9/10 steps right, 0 false steps in the head-look recording | 80k / 35k | **Done 2026-12-05 (standing):** `BodyMoveDetector`, `xrs imu moves`, 5 clip fixtures + 5 tests; 71/80 steps, 10/10 crouch, 0 false in free look; seated leans not detectable → user choice in G3.
| G2b | Camera feasibility (user asked 2026-12-05): record colour camera + IMU together (`tools/Record-ImuMoves.ps1 -Mode camera`: 6× each seated lean, 40 s seated free look, 5× each step direction, 40 s standing free look), then offline optical flow minus the gyro-predicted rotation | leans / forward steps separable from free look in the camera → camera-assisted detection in G3; else seated = hand gesture / roll / keyboard | 40k / 15k | **Done 2026-12-05: not separable** with 2D flow (free look zooms 19–36 %); seated movement stays a G3 choice.
| G3 | Games page: Body moves on/off per trigger, live trigger readout; wired to head look | user walks in Skyrim with the glasses | 60k / 25k | **Built 2026-12-05:** `BodyMoveController` (user rules), `HeadLookEngine.BodyMoves`, Games page switch + state; seated = keyboard for now (hand gesture later, user did not choose). **Test 1 (user):** no false moves; one step forward sometimes sprinted, hard to stop, slow, side strafing unwanted → **fixes:** side step = one step (0.4 s key, the step back to the middle is ignored), a second forward within 1.5 s is the same step, steps decided after 1.0 s instead of 1.4 s (avg 1.30 s from 0.25 s before the trigger, was 1.58; 70/80 steps, 10/10 crouch), every move incl. rejected logged to `%LOCALAPPDATA%\XrealScreenody-moves.log`. Re-test pending.
| G4 | `HandGestureEvents` on the E11 tracker: hold, release, double, swing, point-flick (camera recordings `.xrcam` as fixtures) | replay tests + `xrs hands` live readout | 80k / 35k |
| G5 | Game hands mode + Skyrim combat profile | user: charge + cast, swing, favourites, map in Skyrim | 50k / 20k |
| G6 | All ideas from the tables | per idea | 40k / 15k |
| G7 | Setting: when a game from a list (default Skyrim SE / AE / LE executables) starts while the app runs, start head look + hand control (game hands mode); stop when it exits | user starts Skyrim, both start by themselves | 40k / 15k |

Token savers: fixtures first, so tuning runs on replays, not on the glasses; reuse the E11 tracker and the head-look engine (no new models); build only the projects touched; one-line replies per step; one glasses test per step.

**Risks:** a step from a head IMU may look like a lean or a nod (G0 decides; walk in place is the fallback); the USB cable limits steps to about one in each direction; hands must stay in the camera's view, and fast swings blur at 30 fps; the glasses' USB network froze once with the camera on (2026-12-05).

**User answers (2026-12-05):** plays both standing and seated (seated: lean the upper body instead of stepping, recorded in G0); Skyrim runs by default, so 1 step = run, 2 steps = sprint; a side step keeps strafing until a step back to the middle; all ideas wanted (G6). New: a setting that starts head look and hand control when Skyrim starts while the app runs (G7).

## Later
- Glasses-side reprojection for App head tracking: XREAL renders SBS 3840×1080@60 with 75 ms prediction and 5 % overfill and writes per-frame pose metadata into the top pixel row so the glasses warp to the latest pose (`xreal-sdk-reference.md` §2); needs the metadata format
- Glasses buttons as app hotkeys (photo, recenter, menu events) and pause on take-off (wear sensor) (`xreal-sdk-reference.md` §6)
- Own IddCx driver (WDK + EV cert + attestation signing)
- Air-series HID support
- SBS stereo
- Pin virtual screens next to the real monitor (detect it in the Eye feed)
- Hand gestures beyond pinch (palm menu, swipe between screens)
- Visual-inertial odometry on the colour camera (feature depth + gyro rotation prior) for seated leans and stronger steps; 2D flow was not enough (`docs/findings/body-moves-imu.md` G2b)
