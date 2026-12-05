namespace XrealScreen.Core.Gaming;

/// <summary>Forward / back movement the body asked for.</summary>
public enum BodyGait
{
    Stand,
    Run,
    Sprint,
    Back,
}

/// <summary>Sideways movement the body asked for.</summary>
public enum BodyStrafe
{
    None,
    Left,
    Right,
}

/// <summary>
/// The user's rules for moving with the body (M10, user 2026-12-05) on top of a <see cref="GameInput"/>:
/// a step forward runs, a second one sprints, a step back stops (from standing: walks back, the next step
/// stops); a side step moves one step aside and the step back to the middle does nothing (G3 test); crouch /
/// stand up toggle sneak; running in place keeps running. Skyrim runs by default, so "run" is the forward key and
/// "sprint" adds the sprint key. Call <see cref="Update"/> often (it ends side steps).
/// </summary>
public sealed class BodyMoveController
{
    private readonly GameInput _input;
    private bool _gaitFromRunning;
    private long _strafeUntil;
    private long _lastForward = long.MinValue / 2;
    private long _lastSide = long.MinValue / 2;
    private int _sideOffset; // body steps left of the middle (right is negative)

    public BodyMoveController(GameInput input) => _input = input ?? throw new ArgumentNullException(nameof(input));

    /// <summary>How long a side step holds the strafe key (ms): about one step in Skyrim.</summary>
    public int SideStepMilliseconds { get; init; } = 400;

    /// <summary>
    /// A second forward step sooner than this (ms) is the same step (the trailing foot), not a sprint. G3: one step
    /// forward sometimes sprinted.
    /// </summary>
    public int RepeatForwardMilliseconds { get; init; } = 1500;

    /// <summary>After this long (ms) without a side step the body counts as back in the middle.</summary>
    public int SideReturnMilliseconds { get; init; } = 6000;

    public BodyGait Gait { get; private set; }

    public BodyStrafe Strafe { get; private set; }

    /// <summary>True after a crouch (sneak toggled on) until the stand up.</summary>
    public bool Sneaking { get; private set; }

    /// <summary>Short text for the UI, e.g. "run, strafe left".</summary>
    public string Describe()
    {
        var parts = new List<string>(3);
        if (Gait != BodyGait.Stand)
        {
            parts.Add(Gait switch { BodyGait.Run => "run", BodyGait.Sprint => "sprint", _ => "walk back" });
        }

        if (Strafe != BodyStrafe.None)
        {
            parts.Add(Strafe == BodyStrafe.Left ? "strafe left" : "strafe right");
        }

        if (Sneaking)
        {
            parts.Add("sneak");
        }

        return parts.Count == 0 ? "standing" : string.Join(", ", parts);
    }

    /// <summary>Applies one detected move; returns true when the state changed.</summary>
    public bool Apply(BodyMove move, long nowMs)
    {
        var (gait, strafe, sneaking) = (Gait, Strafe, Sneaking);
        switch (move)
        {
            case BodyMove.StepForward when Gait == BodyGait.Run && nowMs - _lastForward < RepeatForwardMilliseconds:
                break;
            case BodyMove.StepForward:
                _lastForward = nowMs;
                Gait = Gait switch { BodyGait.Stand => BodyGait.Run, BodyGait.Back => BodyGait.Stand, _ => BodyGait.Sprint };
                _gaitFromRunning = false;
                break;
            case BodyMove.StepBack:
                Gait = Gait == BodyGait.Stand ? BodyGait.Back : BodyGait.Stand;
                _gaitFromRunning = false;
                break;
            case BodyMove.StepLeft:
                SideStep(+1, nowMs);
                break;
            case BodyMove.StepRight:
                SideStep(-1, nowMs);
                break;
            case BodyMove.Crouch when !Sneaking:
                Sneaking = true;
                _input.Tap(GameCommand.Sneak, nowMs);
                break;
            case BodyMove.StandUp when Sneaking:
                Sneaking = false;
                _input.Tap(GameCommand.Sneak, nowMs);
                break;
        }

        Push(nowMs);
        return gait != Gait || strafe != Strafe || sneaking != Sneaking;
    }

    /// <summary>Ends a side step once its time is up; returns true when the state changed.</summary>
    public bool Update(long nowMs)
    {
        if (Strafe == BodyStrafe.None || nowMs < _strafeUntil)
        {
            return false;
        }

        Strafe = BodyStrafe.None;
        Push(nowMs);
        return true;
    }

    /// <summary>Running in place starts running; stopping it stops only a run it started. Returns true on a change.</summary>
    public bool SetRunningInPlace(bool running, long nowMs)
    {
        var before = Gait;
        if (running && Gait == BodyGait.Stand)
        {
            Gait = BodyGait.Run;
            _gaitFromRunning = true;
        }
        else if (!running && _gaitFromRunning)
        {
            Gait = BodyGait.Stand;
            _gaitFromRunning = false;
        }

        Push(nowMs);
        return before != Gait;
    }

    /// <summary>
    /// Stops all movement (head look off, glasses lost, stop) and releases every key. Sneak is a toggle in the
    /// game, so <see cref="Sneaking"/> is kept: the next stand up still toggles it off.
    /// </summary>
    public void Stop()
    {
        Gait = BodyGait.Stand;
        Strafe = BodyStrafe.None;
        _gaitFromRunning = false;
        _sideOffset = 0;
        _input.ReleaseAll();
    }

    private void SideStep(int direction, long nowMs)
    {
        if (nowMs - _lastSide > SideReturnMilliseconds)
        {
            _sideOffset = 0;
        }

        _lastSide = nowMs;
        bool returning = _sideOffset * direction < 0;
        _sideOffset = Math.Clamp(_sideOffset + direction, -2, 2);
        if (returning)
        {
            return; // back to the middle: the character stays where the last step put it
        }

        Strafe = direction > 0 ? BodyStrafe.Left : BodyStrafe.Right;
        _strafeUntil = nowMs + SideStepMilliseconds;
    }

    private void Push(long nowMs)
    {
        _input.SetHeld(GameCommand.MoveForward, Gait is BodyGait.Run or BodyGait.Sprint, nowMs);
        _input.SetHeld(GameCommand.Sprint, Gait == BodyGait.Sprint, nowMs);
        _input.SetHeld(GameCommand.MoveBack, Gait == BodyGait.Back, nowMs);
        _input.SetHeld(GameCommand.StrafeLeft, Strafe == BodyStrafe.Left, nowMs);
        _input.SetHeld(GameCommand.StrafeRight, Strafe == BodyStrafe.Right, nowMs);
    }
}
