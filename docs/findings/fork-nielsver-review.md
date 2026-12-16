# Fork review: nielsver/XrealScreen

Reviewed 2026-11-28. Fork of this repo (MIT), author Niels Vervoort. Local clone on the dev PC: `E:\GIT\Screen-Xreal Forks\XrealScreen` (read it, do not merge it). Based on our `ff37749` (16 commits, 2026-10-15/16) plus a merge of our `afa70ca` and 7 HUD/Hands commits (2026-11-03). About 11,000 lines added. Hardware claims below are the fork author's, on an **XREAL One**, not ours.

Porting rule: write it in our code (no second implementation of what we have), credit the fork in `docs/legal/SOURCES.md` (and `THIRD-PARTY-NOTICES.md` if code is ported), never merge the branch as a whole (it deletes our STATUS session log; its ADR-0017–0019 clash with our numbering).

## Improvements to our code (port)
| Idea | Fork location | Status here |
|------|---------------|-------------|
| Control-port SET (brightness, dimmer, display input, scene) | `OneControlWire.cs`, `OneControlClient.cs` | **Done 2026-11-28** in our `ControlWire`/`XrealControlClient` with an allow list; [verified-hw] 1S |
| XREAL One EDID `MRG4101` (0x4101), 3840×1080 | `Core/Devices/GlassesCatalog.cs` (one line) | **Done 2026-11-28** in our `GlassesCatalog` — fork: [from-source:MIT] seen on a One 2026-10-16, not verified here (no One) |
| Capture HMONITOR by GDI device name + retry (WGC `E_INVALIDARG` on a brand-new indirect monitor; top-left point can hit the neighbour) | `Render/Capture/CaptureInterop.MonitorForDevice`, `WorkspaceEngine` (commit `5be8426`) | **Done 2026-11-28** in our `CaptureInterop.MonitorForDevice` + `WorkspaceEngine.OpenCaptureAsync` (name, else centre point; 5 tries, 0.4 s apart) without the fork's gradient frame; not yet run on the glasses |
| Windows on virtual screens go back to the desk on stop; off-screen rescue | `Host/DeskWindows.cs`, `Display/WindowMover.RescueOffScreen`, `WorkspaceRecovery` (`ab69c61`) | **Done 2026-11-28** in our `Display.DeskPlacement`, `WindowMover.RescueOffScreen`, `Host.DeskWindows` (stop: windows off the virtual screens to the home monitor before removal, then off-screen rescue; recovery: rescue). App open hook not taken (opt-in feature). Not yet run on the glasses |
| `IGlassesScene` seam in the presenter | `Render/Scene/IGlassesScene.cs` | only if a second scene is built |

## New features (optional, decide per item)
- ~~Connect check + Send setup~~ — **done 2026-11-28** as our `Host.GlassesLink` + `Core.Workspace.GlassesPictureSetup` on `XrealControlClient`; head tracking asks for UltraWide Off at 120 Hz, glasses anchor for the native mode of the glasses' current UltraWide setting (3840×1080 in 32:9), not the fork's 3840×1080 for both.
- ~~Send active window to screen 1–6 (Ctrl+Alt+1…6), cursor to main screen (Ctrl+Alt+0)~~ — **done 2026-11-28** (C4; our Ctrl+Alt+0 goes to the middle virtual screen instead, user's choice) as our `Host.ScreenKeys` + app `ScreenKeyHook`: a low-level keyboard hook that only counts the left Alt, so AltGr characters (@ £ $ € } in Swedish) still type; no tray items or desk-actions panel (the tray would be the active window).
- ~~Hands page + Ctrl+Alt+J + tray item (= our M9 E3 app part)~~ — **done 2026-11-28** as our own `HandsViewModel` + `Host.Hands.HandControlService` (the fork's files were not read).
- App opened from a virtual screen opens there (`App/AppOpenHook.cs`, global WinEvent hook): opt-in only.
- Glasses-anchor grid of 4–6 screens, width/height/margin sliders, frame styles (`Core/Workspace/AnchorSplit.cs`).
- Clear HUD mode (flight marks, glance actions): own mode, needs an ADR.

## Downgrades for us (do not take)
- Head tracking forced to 3840×1080: on the 1S that is UltraWide 32:9, 60 Hz only, instead of 120 Hz [verified-hw 2026-09-26, `xreal-1s-hardware.md`].
- Rounded screen corners: glasses-anchor screens are 1:1 desktop pixels, so the corners (window close button) are cut; the fork changed our corner test to expect that.
- Gradient frame default (36 px) and glasses-anchor width default 50 %: cover the see-through room and shrink the screens.
- "Off (16:9)" renamed "Full picture": no longer matches the glasses OSD name.
- Second control client next to ours; `WorkspaceViewModel` +750 lines.
- Website workflow skips silently without FTP secrets: on our repo a missed deploy would no longer fail. Only acceptable if it skips just for forks.
- Grok CLI on a live mirror of the main monitor: uploads a screenshot about every 10 s and runs the CLI with `--yolo`. Conflicts with our privacy policy.
