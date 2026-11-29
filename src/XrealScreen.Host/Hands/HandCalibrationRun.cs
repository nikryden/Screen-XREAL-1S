using System.Drawing;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>Result of a finished 5-point calibration: saved when <see cref="Accepted"/>, otherwise started again.</summary>
public sealed record HandCalibrationOutcome(bool Accepted, HandCalibration Calibration, double RmsError, string Message);

/// <summary>
/// 5-point hand calibration (M9 E3): green dots in <see cref="HandTargetWindow"/>, the user points the index knuckle at
/// each and holds still until the dwell ring fills. Shared by the app's Hands page and <c>xrs hands control --calibrate</c>.
/// Feed every frame to <see cref="OnFrame"/> while <see cref="Active"/>; run the engine with dwell clicks only and
/// output off (a relaxed hand reads close to "pinched": E3 test 2026-11-01, 7 of 8 calibrations spoiled by stray pinches).
/// </summary>
public sealed class HandCalibrationRun(HandTargetWindow? window, HandCalibrationStore store, System.Drawing.Size camera)
{
    /// <summary>Largest accepted RMS error (screen fractions); a wrong point skews the whole screen.</summary>
    public const double MaxError = 0.1;

    /// <summary>A screen corner closer than this to the camera edge (px) cannot be reached reliably.</summary>
    public const double CameraEdgeMargin = 25;

    /// <summary>Dot positions as fractions of the target area.</summary>
    public static readonly (double U, double V)[] Targets = [(0.15, 0.15), (0.85, 0.15), (0.85, 0.85), (0.15, 0.85), (0.5, 0.5)];

    private readonly List<CalibrationPoint> _points = [];
    private readonly Queue<(double T, float X, float Y)> _anchors = new();
    private double _lastPointSeconds;
    private bool _openedSincePoint;
    private volatile bool _active;

    /// <summary>True while dots are shown and frames are taken.</summary>
    public bool Active => _active;

    /// <summary>Raised with the number of points taken so far (1…5).</summary>
    public event Action<int>? PointTaken;

    /// <summary>The saved calibration, or null when none is saved or it is too poor to use.</summary>
    public static HandCalibrationStore.Saved? LoadUsable(HandCalibrationStore store, System.Drawing.Size camera)
    {
        ArgumentNullException.ThrowIfNull(store);
        var saved = store.Load();

        // a bad calibration can even swap the axes (user, E3 test 2026-11-01): never use it; one made for another camera neither
        return saved is not null && saved.RmsError <= MaxError
            && saved.CameraWidth == camera.Width && saved.CameraHeight == camera.Height
            && saved.Calibration.CoversScreenInsideCamera(camera.Width, camera.Height, CameraEdgeMargin)
            ? saved
            : null;
    }

    /// <summary>Shows the first dot and starts taking points.</summary>
    public void Begin(string? firstText = null)
    {
        _points.Clear();
        _anchors.Clear();
        _openedSincePoint = false;
        _active = true;
        ShowTarget(firstText);
    }

    /// <summary>Shows the current dot and its instructions again (after a waiting text).</summary>
    public void ShowCurrentDot()
    {
        if (_active)
        {
            ShowTarget(null);
        }
    }

    /// <summary>Stops taking points (the window stays as it is).</summary>
    public void Cancel() => _active = false;

    /// <summary>Feeds one frame; returns the outcome once the fifth point was taken, else null.</summary>
    public HandCalibrationOutcome? OnFrame(HandControlFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!_active || TakePoint(frame.Hand, frame.Output.Action) is not { } points)
        {
            return null;
        }

        var fit = HandCalibration.Fit(points);
        double rms = fit.RmsError(points);
        bool reachable = frame.Camera is not { } cam || fit.CoversScreenInsideCamera(cam.Width, cam.Height, CameraEdgeMargin);
        if (rms > MaxError || !reachable)
        {
            // a wrong point (double pinch, pinch at the wrong dot) skews the whole screen: start over (E3 test 2026-11-01)
            string why = reachable ? $"error {rms:F3} > {MaxError}" : "a screen corner is outside the camera view";
            Begin($"That calibration was not accurate ({why}). Again: {DotText(0)}");
            return new HandCalibrationOutcome(false, fit, rms, $"Calibration rejected ({why}); starting again.");
        }

        store.Save(new HandCalibrationStore.Saved(fit, rms, DateTimeOffset.Now, points.Count, camera.Width, camera.Height));
        return new HandCalibrationOutcome(true, fit, rms, $"Calibration saved (error {rms:F3}{(rms > 0.05 ? " - high, consider calibrating again" : "")}).");
    }

    private List<CalibrationPoint>? TakePoint(HandResult? hand, PointerAction action)
    {
        // a release can come in a frame without a hand (hand briefly lost): it still counts as "opened"
        if (action == PointerAction.ButtonUp)
        {
            _openedSincePoint = true;
        }

        if (hand is null)
        {
            return null;
        }

        var (ax, ay) = HandPointer.Anchor(hand);
        double t = hand.TimestampNs / 1e9;
        _anchors.Enqueue((t, ax, ay));
        while (_anchors.Count > 0 && _anchors.Peek().T < t - 1)
        {
            _anchors.Dequeue();
        }

        // a point only counts after the hand opened again and 1 s passed, so a double click cannot take the next dot
        if (action != PointerAction.ButtonDown || (_points.Count > 0 && (!_openedSincePoint || t - _lastPointSeconds < 1.0)))
        {
            return null;
        }

        // median knuckle position over 0.3 s just before the click started (the hand moves while clicking)
        var recent = _anchors.Where(a => a.T >= t - 0.43 && a.T <= t - 0.13).ToList();
        if (recent.Count == 0)
        {
            recent = [_anchors.First(a => a.T >= t - 0.13)];
        }

        float mx = recent.Select(a => a.X).Order().ElementAt(recent.Count / 2);
        float my = recent.Select(a => a.Y).Order().ElementAt(recent.Count / 2);
        var (u, v) = Targets[_points.Count];
        _points.Add(new CalibrationPoint(mx, my, u, v));
        _lastPointSeconds = t;
        _openedSincePoint = false;
        PointTaken?.Invoke(_points.Count);
        if (_points.Count < Targets.Length)
        {
            ShowTarget(null);
            return null;
        }

        _active = false;
        return [.. _points];
    }

    private void ShowTarget(string? text)
    {
        var (u, v) = Targets[_points.Count];
        window?.ShowTarget(u, v, 36, Color.LimeGreen);
        window?.SetText(text ?? DotText(_points.Count));
    }

    private static string DotText(int index) =>
        $"Calibration {index + 1} of {Targets.Length}: hold your hand relaxed, point the white-ring knuckle at the green dot, then hold still until the green ring fills (pinches are ignored while calibrating). Esc cancels.";
}
