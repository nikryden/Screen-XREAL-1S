using System.Numerics;
using XrealScreen.Core.Tracking;

namespace XrealScreen.Core.Gaming;

/// <summary>A body move seen in the glasses IMU (M10, ADR-0017).</summary>
public enum BodyMove
{
    StepForward,
    StepBack,
    StepLeft,
    StepRight,
    Crouch,
    StandUp,
}

/// <summary>One detected move; displacement in metres in the head's heading frame (forward, left, up).</summary>
/// <param name="Seconds">How long the move was watched before the decision (latency of the event).</param>
/// <param name="Accepted">False for a move rejected as a nod or look (see <see cref="BodyMoveDetector.LastRejected"/>).</param>
public readonly record struct BodyMoveEvent(long TimestampNs, BodyMove Move, float Forward, float Left, float Up, float MaxTiltDps, float MaxTurnDps = 0, float Seconds = 0, bool Accepted = true);

/// <summary>Thresholds of <see cref="BodyMoveDetector"/>; defaults tuned on the G0 recordings (docs/findings/body-moves-imu.md).</summary>
public sealed record BodyMoveSettings
{
    /// <summary>+1 or −1: direction of the accelerometer relative to the motion.</summary>
    public float AccelSign { get; init; } = 1f;

    /// <summary>Smoothed linear acceleration (m/s²) that starts looking at a move.</summary>
    public float StartAccel { get; init; } = 1.0f;

    /// <summary>Below this (m/s²) for <see cref="RestSeconds"/> the move has ended.</summary>
    public float RestAccel { get; init; } = 0.35f;

    public float RestSeconds { get; init; } = 0.15f;

    public float MinSeconds { get; init; } = 0.35f;

    public float MaxSeconds { get; init; } = 1.4f;

    /// <summary>Integration starts this long before the trigger (the slow start of a step).</summary>
    public float PreSeconds { get; init; } = 0.25f;

    /// <summary>Forward / back displacement (m) that counts as a step.</summary>
    public float MinStep { get; init; } = 0.12f;

    /// <summary>Sideways displacement (m) that counts as a side step. Forward / back steps sway sideways up to ~0.26 m.</summary>
    public float MinSideStep { get; init; } = 0.2f;

    /// <summary>A side step moves forward / back less than this share of its sideways distance (G0: ≤ 0.3).</summary>
    public float SideStepPurity { get; init; } = 0.35f;

    /// <summary>Vertical displacement (m) that counts as crouch / stand up.</summary>
    public float MinVertical { get; init; } = 0.12f;

    /// <summary>Head pitch/roll speed (°/s) above which the move is a nod or a look, not a step.</summary>
    public float MaxTiltDps { get; init; } = 28f;

    /// <summary>Head turn speed around the vertical (°/s) above which the move is a look, not a step (G0 steps: ≤ 16).</summary>
    public float MaxTurnDps { get; init; } = 45f;

    public float CooldownSeconds { get; init; } = 0.3f;

    /// <summary>
    /// Longest capture of a step (s) when the head moved mostly sideways or forward; crouch / stand up are slower
    /// and use <see cref="MaxSeconds"/>. A shorter window decides sooner (G3: 1.0 s keeps the step score).
    /// </summary>
    public float StepMaxSeconds { get; init; } = 1.0f;

    /// <summary>
    /// No moves this long after the start or a gap (the tracker and gravity estimate settle), and after it not
    /// before the head has been at rest for <see cref="RestSeconds"/>, so a move is never caught halfway.
    /// </summary>
    public float WarmupSeconds { get; init; } = 2f;

    /// <summary>Time constant of the gravity estimate in the world frame (paused during a move).</summary>
    public float GravitySeconds { get; init; } = 1.5f;

    /// <summary>Low-pass corner (Hz) on the linear acceleration.</summary>
    public float SmoothHz { get; init; } = 8f;

    /// <summary>Walk-in-place bounce (vertical RMS, m/s²) above which single steps are not looked for.</summary>
    public float WalkInPlaceSuppress { get; init; } = 1.5f;

    /// <summary>Bounce that switches <see cref="BodyMoveDetector.WalkingInPlace"/> on (G0: running in place 3.9, free look ≤ 0.8, a hop is a short spike).</summary>
    public float WalkInPlaceOn { get; init; } = 2.0f;

    /// <summary>Bounce below which walking in place ends.</summary>
    public float WalkInPlaceOff { get; init; } = 1.0f;

    /// <summary>How long the bounce must stay past a threshold before the state changes.</summary>
    public float WalkInPlaceHoldSeconds { get; init; } = 0.5f;
}

/// <summary>
/// Finds steps, crouch / stand up and walking in place from IMU samples and the tracker's pose (M10 G2).
/// The world-frame acceleration minus a slow gravity estimate gives the linear acceleration; a move starts
/// when it exceeds <see cref="BodyMoveSettings.StartAccel"/>, and its displacement is integrated from a
/// little before that until the head is at rest, with the velocity detrended to end at zero. Moves with a
/// fast pitch/roll (nods) are rejected. One instance per stream, one thread.
/// </summary>
public sealed class BodyMoveDetector
{
    private const int Capacity = 4096;

    private readonly Sample[] _ring = new Sample[Capacity];
    private readonly List<Sample> _move = new(Capacity);
    private int _ringHead;
    private int _ringCount;
    private long _lastNs;
    private bool _gravityReady;
    private Vector3 _gravity;
    private Vector3 _smooth;
    private Vector3 _lastForward = Vector3.UnitX;
    private bool _capturing;
    private float _captureSeconds;
    private float _restSeconds;
    private float _cooldown;
    private float _bounceSlow;
    private float _bounceBand;
    private float _bounceMs;
    private float _walkTimer;
    private Vector3 _velocity;
    private float _peakHorizontal;
    private float _peakVertical;
    private float _warmup;
    private bool _armed;

    public BodyMoveDetector(BodyMoveSettings? settings = null) => Settings = settings ?? new BodyMoveSettings();

    public BodyMoveSettings Settings { get; set; }

    /// <summary>Vertical bounce RMS (m/s², 1–5 Hz band, about 1 s): walking or running in place.</summary>
    public float WalkInPlaceRms => MathF.Sqrt(_bounceMs);

    /// <summary>True while the user runs (or walks briskly) in place; slow walking in place is too weak to see.</summary>
    public bool WalkingInPlace { get; private set; }

    /// <summary>The last move dropped as a nod or look (for logs and tuning); its <see cref="BodyMoveEvent.Move"/> is a guess.</summary>
    public BodyMoveEvent? LastRejected { get; private set; }

    /// <summary>Moves dropped for a fast pitch/roll or turn (nods, looks).</summary>
    public int Rejected { get; private set; }

    /// <summary>Feeds one sample with the pose the tracker made of it; returns a move when one has just ended.</summary>
    public BodyMoveEvent? Update(in ImuSample sample, in HeadPose pose)
    {
        var s = Settings;
        if (_lastNs == 0)
        {
            _lastNs = sample.TimestampNs;
            _warmup = s.WarmupSeconds;
            _armed = false;
            return null;
        }

        float dt = (sample.TimestampNs - _lastNs) * 1e-9f;
        _lastNs = sample.TimestampNs;
        if (dt <= 0f || dt > 0.05f)
        {
            Reset();
            return null;
        }

        var world = Vector3.Transform(sample.Accel, pose.World);
        if (!_gravityReady)
        {
            _gravity = world;
            _gravityReady = true;
        }
        else if (!_capturing)
        {
            _gravity += (world - _gravity) * MathF.Min(1f, dt / s.GravitySeconds);
        }

        var linear = (world - _gravity) * s.AccelSign;
        float alpha = 1f - MathF.Exp(-2f * MathF.PI * s.SmoothHz * dt);
        _smooth += (linear - _smooth) * alpha;

        // heading frame: head forward flattened onto the horizontal plane
        var forward = Vector3.Transform(Vector3.UnitX, pose.World);
        forward.Z = 0;
        if (forward.LengthSquared() > 0.04f)
        {
            _lastForward = Vector3.Normalize(forward);
        }

        var left = Vector3.Cross(Vector3.UnitZ, _lastForward);
        var local = new Vector3(Vector3.Dot(_smooth, _lastForward), Vector3.Dot(_smooth, left), _smooth.Z);

        // pitch/roll speed: gyro without the part around the vertical
        var upBody = Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(pose.World));
        float turn = Vector3.Dot(sample.Gyro, upBody);
        var tilt = sample.Gyro - (turn * upBody);
        float tiltDps = tilt.Length() * (180f / MathF.PI);
        float turnDps = MathF.Abs(turn) * (180f / MathF.PI);

        UpdateBounce(linear.Z, dt);
        bool toward = WalkingInPlace ? WalkInPlaceRms < s.WalkInPlaceOff : WalkInPlaceRms > s.WalkInPlaceOn;
        _walkTimer = toward ? _walkTimer + dt : 0f;
        if (_walkTimer >= s.WalkInPlaceHoldSeconds)
        {
            WalkingInPlace = !WalkingInPlace;
            _walkTimer = 0f;
        }

        var current = new Sample(dt, local, tiltDps, turnDps);
        Push(current);
        _cooldown = MathF.Max(0f, _cooldown - dt);
        _warmup = MathF.Max(0f, _warmup - dt);
        if (!_armed)
        {
            _restSeconds = local.Length() < s.RestAccel ? _restSeconds + dt : 0f;
            _armed = _warmup <= 0f && _restSeconds >= s.RestSeconds;
        }

        if (!_capturing)
        {
            bool quiet = WalkInPlaceRms > s.WalkInPlaceSuppress || _cooldown > 0f || !_armed;
            if (!quiet && local.Length() > s.StartAccel)
            {
                StartCapture();
            }

            return null;
        }

        _move.Add(current);
        _captureSeconds += dt;
        _restSeconds = local.Length() < s.RestAccel ? _restSeconds + dt : 0f;
        _velocity += local * dt;
        float horizontal = MathF.Sqrt((_velocity.X * _velocity.X) + (_velocity.Y * _velocity.Y));
        _peakHorizontal = MathF.Max(_peakHorizontal, horizontal);
        _peakVertical = MathF.Max(_peakVertical, MathF.Abs(_velocity.Z));
        float limit = _peakVertical > _peakHorizontal ? s.MaxSeconds : s.StepMaxSeconds;
        if ((_captureSeconds >= s.MinSeconds && _restSeconds >= s.RestSeconds) || _captureSeconds >= limit || _move.Count >= Capacity)
        {
            _capturing = false;
            _cooldown = s.CooldownSeconds;
            return Classify(sample.TimestampNs);
        }

        return null;
    }

    /// <summary>Forgets the history (after a gap in the stream or a reconnect).</summary>
    public void Reset()
    {
        _ringCount = 0;
        _capturing = false;
        _warmup = Settings.WarmupSeconds;
        _armed = false;
        _restSeconds = 0f;
        _move.Clear();
        _smooth = Vector3.Zero;
        _gravityReady = false;
        _bounceSlow = _bounceBand = _bounceMs = _walkTimer = 0f;
        WalkingInPlace = false;
    }

    private void StartCapture()
    {
        _move.Clear();
        float pre = 0f;
        int start = _ringCount;
        while (start > 0 && pre < Settings.PreSeconds)
        {
            start--;
            pre += _ring[(_ringHead - _ringCount + start + Capacity) % Capacity].Dt;
        }

        for (int i = start; i < _ringCount; i++)
        {
            _move.Add(_ring[(_ringHead - _ringCount + i + Capacity) % Capacity]);
        }

        _capturing = true;
        _captureSeconds = 0f;
        _velocity = Vector3.Zero;
        foreach (var m in _move)
        {
            _velocity += m.Accel * m.Dt;
        }

        _peakHorizontal = _peakVertical = 0f;
        _restSeconds = 0f;
    }

    private BodyMoveEvent? Classify(long timestampNs)
    {
        var s = Settings;
        float total = 0f, maxTilt = 0f, maxTurn = 0f;
        var velocity = Vector3.Zero;
        foreach (var m in _move)
        {
            velocity += m.Accel * m.Dt;
            total += m.Dt;
            maxTilt = MathF.Max(maxTilt, m.TiltDps);
            maxTurn = MathF.Max(maxTurn, m.TurnDps);
        }

        // detrend: the head is at rest before and after a step, so remove a linear velocity drift
        var drift = velocity;
        var v = Vector3.Zero;
        var displacement = Vector3.Zero;
        float t = 0f;
        foreach (var m in _move)
        {
            v += m.Accel * m.Dt;
            t += m.Dt;
            displacement += (v - (drift * (t / total))) * m.Dt;
        }

        _move.Clear();
        if (maxTilt > s.MaxTiltDps || maxTurn > s.MaxTurnDps)
        {
            Rejected++;
            LastRejected = new BodyMoveEvent(timestampNs, Guess(displacement), displacement.X, displacement.Y, displacement.Z, maxTilt, maxTurn, total, Accepted: false);
            return null;
        }

        float forward = MathF.Abs(displacement.X), side = MathF.Abs(displacement.Y);
        float horizontal = MathF.Sqrt((forward * forward) + (side * side));
        BodyMove move;
        if (MathF.Abs(displacement.Z) >= s.MinVertical && MathF.Abs(displacement.Z) > horizontal)
        {
            move = displacement.Z < 0 ? BodyMove.Crouch : BodyMove.StandUp;
        }
        else if (side >= s.MinSideStep && forward < s.SideStepPurity * side)
        {
            move = displacement.Y > 0 ? BodyMove.StepLeft : BodyMove.StepRight;
        }
        else if (forward >= s.MinStep)
        {
            // forward / back steps sway sideways (weight shift), so only the forward part decides
            move = displacement.X > 0 ? BodyMove.StepForward : BodyMove.StepBack;
        }
        else
        {
            return null;
        }

        return new BodyMoveEvent(timestampNs, move, displacement.X, displacement.Y, displacement.Z, maxTilt, maxTurn, total);
    }

    private static BodyMove Guess(Vector3 d) =>
        MathF.Abs(d.Z) > MathF.Max(MathF.Abs(d.X), MathF.Abs(d.Y)) ? (d.Z < 0 ? BodyMove.Crouch : BodyMove.StandUp)
        : MathF.Abs(d.X) >= MathF.Abs(d.Y) ? (d.X > 0 ? BodyMove.StepForward : BodyMove.StepBack)
        : (d.Y > 0 ? BodyMove.StepLeft : BodyMove.StepRight);

    private void UpdateBounce(float vertical, float dt)
    {
        // band 1–5 Hz: high-pass by removing a 1 Hz low-pass, then a 5 Hz low-pass; mean square over ~1 s
        _bounceSlow += (vertical - _bounceSlow) * (1f - MathF.Exp(-2f * MathF.PI * 1f * dt));
        _bounceBand += (vertical - _bounceSlow - _bounceBand) * (1f - MathF.Exp(-2f * MathF.PI * 5f * dt));
        _bounceMs += ((_bounceBand * _bounceBand) - _bounceMs) * MathF.Min(1f, dt / 1f);
    }

    private void Push(in Sample sample)
    {
        _ring[_ringHead] = sample;
        _ringHead = (_ringHead + 1) % Capacity;
        _ringCount = Math.Min(_ringCount + 1, Capacity);
    }

    private readonly record struct Sample(float Dt, Vector3 Accel, float TiltDps, float TurnDps);
}
