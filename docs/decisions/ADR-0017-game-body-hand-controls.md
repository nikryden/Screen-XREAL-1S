# ADR-0017: Game controls from steps and hand gestures

- **Status:** Proposed
- **Date:** 2026-12-05

## Context
Head look (ADR-0011) turns the camera in games such as Skyrim. The user wants their body to do more: a real step forward starts walking, two steps run, a step back stops or walks back, a step to the side strafes. With hand control on, hand shapes and moves trigger game actions: a left fist charges a spell and opening it casts, a swing of the right hand attacks, pointing up or down changes weapon, and a quick double palm opens the map. Only the glasses' sensors are available: the IMU (about 1000 Hz, 3DoF orientation, raw acceleration) and the Eye colour camera (about 30 fps, hand tracker with left/right + open / point / pinch / fist, M9 E11).

## Decision
Game controls are a **profile of triggers mapped to key and mouse-button actions**, sent with `SendInput` as scan codes, and only while the game window has focus.
- **Triggers** come from two new detectors: `StepDetector` (gravity-free head acceleration in the world frame from the existing tracker: step forward / back / left / right, crouch, jump; walk-in-place as an alternative) and `HandGestureEvents` (built on the E11 tracker output: hold, release, double, swing, point-flick up/down).
- **Actions** are press, release, hold-while, tap (ms) and toggle; a profile is a JSON file with a default profile for Skyrim's default keys, which the user can edit.
- **Safety:** every held key is released on stop, focus loss, an IMU stall (1.5 s), a lost hand (0.5 s) and Ctrl+Alt+H off. Each trigger can be switched off on its own; the whole feature is off by default.
- **No game state is read:** no memory reading, no mods, no screen reading. "Combat mode" is the app's own state, switched by the gesture that draws the weapon, with a resync hotkey.

## Consequences
- + Works for any game with key bindings; Skyrim is just the first profile.
- + No anti-cheat-sensitive techniques (only `SendInput`, as head look already does).
- − Step detection from a head IMU is unproven: it needs recordings and may be too noisy (then walk-in-place).
- − The app's combat state can drift from the game's state (resync hotkey).
- − Hands must stay in the Eye camera's view; fast swings blur at 30 fps.

## Alternatives
- Read game state (memory, SKSE plugin): more exact, but per-game, fragile and against the clean-room and safety rules. Rejected.
- Virtual gamepad (ViGEmBus): analog walk speed, but needs a driver and the game's gamepad mode. Possible later for analog movement.
- Lean instead of steps: conflicts with head look (pitch). Kept only as an idea.
