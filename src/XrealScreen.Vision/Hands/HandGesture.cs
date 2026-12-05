namespace XrealScreen.Vision.Hands;

public enum HandSide
{
    Left,
    Right,
}

/// <summary>What one hand shows, from its 21 landmarks.</summary>
public enum HandGesture
{
    /// <summary>None of the gestures below (a relaxed or half-closed hand).</summary>
    Relaxed,

    /// <summary>All four fingers stretched.</summary>
    Open,

    /// <summary>Index finger stretched, the other three bent.</summary>
    Point,

    /// <summary>Thumb tip on the index tip.</summary>
    Pinch,

    /// <summary>All four fingers bent into the palm.</summary>
    Fist,
}

/// <summary>Sorts a hand into a <see cref="HandGesture"/> from its joints (no model; works on any tracker output).</summary>
public static class HandGestureClassifier
{
    /// <summary><see cref="HandResult.PinchRatio3D"/> below this is a pinch (the pinch detector closes at 0.25 in 2D).</summary>
    public const float PinchRatio = 0.3f;

    /// <summary>A finger is stretched when its tip is this much farther from the wrist than its middle joint.</summary>
    internal const float ExtendedRatio = 1.12f;

    /// <summary>A finger is bent when its tip is no farther from the wrist than its middle joint.</summary>
    internal const float CurledRatio = 1.0f;

    private static readonly int[] FingerBases = [HandJoint.IndexBase, HandJoint.MiddleBase, 13, 17];

    public static HandGesture Classify(HandResult hand)
    {
        ArgumentNullException.ThrowIfNull(hand);
        var l = hand.Landmarks;
        int extended = 0, curled = 0;
        var states = new FingerState[FingerBases.Length];
        for (int f = 0; f < FingerBases.Length; f++)
        {
            states[f] = Finger(l, FingerBases[f]);
            extended += states[f] == FingerState.Extended ? 1 : 0;
            curled += states[f] == FingerState.Curled ? 1 : 0;
        }

        if (curled == 4)
        {
            return HandGesture.Fist; // before pinch: the thumb rests on the bent index finger in a fist
        }

        if (hand.PinchRatio3D < PinchRatio)
        {
            return HandGesture.Pinch;
        }

        if (states[0] == FingerState.Extended && states[1] != FingerState.Extended && states[2] == FingerState.Curled && states[3] == FingerState.Curled)
        {
            return HandGesture.Point;
        }

        return extended == 4 ? HandGesture.Open : HandGesture.Relaxed;
    }

    internal enum FingerState
    {
        Between,
        Extended,
        Curled,
    }

    /// <summary>Finger from its base joint (index 5, middle 9, ring 13, little 17): base, middle joint = base + 1, tip = base + 3.</summary>
    internal static FingerState Finger(ReadOnlySpan<HandPoint> l, int baseJoint)
    {
        var wrist = l[HandJoint.Wrist];
        float pip = Distance(wrist, l[baseJoint + 1]);
        float tip = Distance(wrist, l[baseJoint + 3]);
        if (pip <= 0)
        {
            return FingerState.Between;
        }

        float ratio = tip / pip;
        return ratio > ExtendedRatio ? FingerState.Extended : ratio <= CurledRatio ? FingerState.Curled : FingerState.Between;
    }

    private static float Distance(HandPoint a, HandPoint b) =>
        MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
}

/// <summary>Shows a new gesture only after it was seen in <see cref="FramesToChange"/> frames in a row, so labels do not flicker.</summary>
public sealed class HandGestureFilter
{
    public int FramesToChange { get; init; } = 2;

    private HandGesture _candidate;
    private int _count;

    public HandGesture Shown { get; private set; }

    public HandGesture Update(HandGesture gesture)
    {
        if (gesture == Shown)
        {
            _count = 0;
            return Shown;
        }

        _count = gesture == _candidate ? _count + 1 : 1;
        _candidate = gesture;
        if (_count >= FramesToChange)
        {
            Shown = gesture;
            _count = 0;
        }

        return Shown;
    }

    public void Reset()
    {
        Shown = HandGesture.Relaxed;
        _candidate = HandGesture.Relaxed;
        _count = 0;
    }
}
