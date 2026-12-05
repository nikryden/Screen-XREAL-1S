using XrealScreen.Vision.Hands;

namespace XrealScreen.Vision.Tests;

public class HandGestureTests
{
    [Fact]
    public void AllFingersStretched_IsOpen() =>
        Assert.Equal(HandGesture.Open, HandGestureClassifier.Classify(SyntheticHand.Result(SyntheticHand.Build())));

    [Fact]
    public void AllFingersBent_IsFist() =>
        Assert.Equal(HandGesture.Fist, HandGestureClassifier.Classify(SyntheticHand.Result(SyntheticHand.Build(index: Finger.Bent, middle: Finger.Bent, ring: Finger.Bent, little: Finger.Bent))));

    [Fact]
    public void OnlyIndexStretched_IsPoint() =>
        Assert.Equal(HandGesture.Point, HandGestureClassifier.Classify(SyntheticHand.Result(SyntheticHand.Build(middle: Finger.Bent, ring: Finger.Bent, little: Finger.Bent))));

    [Fact]
    public void ThumbOnIndexTip_IsPinch_EvenWithTheOtherFingersOpen() =>
        Assert.Equal(HandGesture.Pinch, HandGestureClassifier.Classify(SyntheticHand.Result(SyntheticHand.Build(pinch: true))));

    [Fact]
    public void HalfBentFingers_AreRelaxed() =>
        Assert.Equal(HandGesture.Relaxed, HandGestureClassifier.Classify(SyntheticHand.Result(SyntheticHand.Build(index: Finger.Half, middle: Finger.Half, ring: Finger.Half, little: Finger.Half))));

    [Theory]
    [InlineData(0.9f, HandSide.Right)]
    [InlineData(0.5f, HandSide.Right)]
    [InlineData(0.1f, HandSide.Left)]
    public void Side_FollowsTheHandednessScore(float handedness, HandSide expected) =>
        Assert.Equal(expected, SyntheticHand.Result(SyntheticHand.Build(), handedness).Side);

    [Fact]
    public void Filter_ShowsANewGestureOnlyAfterTwoFramesInARow()
    {
        var filter = new HandGestureFilter();

        Assert.Equal(HandGesture.Relaxed, filter.Update(HandGesture.Pinch));
        Assert.Equal(HandGesture.Relaxed, filter.Update(HandGesture.Open)); // a different one starts over
        Assert.Equal(HandGesture.Open, filter.Update(HandGesture.Open));
        Assert.Equal(HandGesture.Open, filter.Update(HandGesture.Fist)); // one odd frame does not flicker
        Assert.Equal(HandGesture.Open, filter.Update(HandGesture.Open));

        filter.Reset();
        Assert.Equal(HandGesture.Relaxed, filter.Shown);
    }
}

public enum Finger
{
    Stretched,
    Half,
    Bent,
}

/// <summary>A hand made of 21 joints, fingers up (image y down): wrist 100 px below the middle-finger knuckle.</summary>
public static class SyntheticHand
{
    public static HandPoint[] Build(Finger index = Finger.Stretched, Finger middle = Finger.Stretched, Finger ring = Finger.Stretched, Finger little = Finger.Stretched, bool pinch = false, float cx = 200, float cy = 200)
    {
        var p = new HandPoint[HandJoint.Count];
        p[0] = new(cx, cy + 100, 0);
        p[1] = new(cx - 30, cy + 70, 0);
        p[2] = new(cx - 50, cy + 40, 0);
        p[3] = new(cx - 65, cy + 15, 0);
        p[4] = new(cx - 75, cy - 5, 0);
        SetFinger(p, 5, cx - 25, cy, index);
        SetFinger(p, 9, cx, cy, middle);
        SetFinger(p, 13, cx + 22, cy, ring);
        SetFinger(p, 17, cx + 42, cy, little);
        if (pinch)
        {
            p[4] = new(p[8].X + 3, p[8].Y + 3, 0);
        }

        return p;
    }

    public static HandResult Result(HandPoint[] landmarks, float handedness = 0.9f) =>
        new(landmarks, 0.99f, handedness, new RotatedRect(200, 200, 300, 0), false, 0);

    private static void SetFinger(HandPoint[] p, int baseJoint, float x, float y, Finger finger)
    {
        p[baseJoint] = new(x, y, 0);
        (float pip, float dip, float tip) = finger switch
        {
            Finger.Stretched => (-40f, -65f, -85f),
            Finger.Half => (-40f, -50f, -45f),
            _ => (-30f, -10f, 15f), // folded back towards the palm
        };
        p[baseJoint + 1] = new(x, y + pip, 0);
        p[baseJoint + 2] = new(x, y + dip, 0);
        p[baseJoint + 3] = new(x, y + tip, 0);
    }
}
