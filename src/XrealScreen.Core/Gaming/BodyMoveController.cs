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
/// stops); a side step strafes until the step back to the middle; crouch / stand up toggle sneak; running
/// in place keeps running. Skyrim runs by default, so "run" is the forward key and "sprint" adds the sprint key.
/// </summary>
public sealed class BodyMoveController
{
    private readonly GameInput _input;
    private bool _gaitFromRunning;

    public BodyMoveController(GameInput input) => _input = input ?? throw new ArgumentNullException(nameof(input));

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
            case BodyMove.StepForward:
                Gait = Gait switch { BodyGait.Stand => BodyGait.Run, BodyGait.Back => BodyGait.Stand, _ => BodyGait.Sprint };
                _gaitFromRunning = false;
                break;
            case BodyMove.StepBack:
                Gait = Gait == BodyGait.Stand ? BodyGait.Back : BodyGait.Stand;
                _gaitFromRunning = false;
                break;
            case BodyMove.StepLeft:
                Strafe = Strafe == BodyStrafe.Right ? BodyStrafe.None : BodyStrafe.Left;
                break;
            case BodyMove.StepRight:
                Strafe = Strafe == BodyStrafe.Left ? BodyStrafe.None : BodyStrafe.Right;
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
        _input.ReleaseAll();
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
