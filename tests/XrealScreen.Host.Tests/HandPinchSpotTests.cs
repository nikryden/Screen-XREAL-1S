using System.Drawing;
using XrealScreen.Host.Hands;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Tests;

public class HandPinchSpotTests
{
    [Fact]
    public void BeforeAPinch_TheSpotIsHalfAHandBeyondTheIndexKnuckle()
    {
        // fingers up, wrist -> middle knuckle 60 px: half a hand = 30 px above the index knuckle (625, 360)
        var (x, y) = new HandPinchSpot().Locate(Hand(), pinched: false);

        Assert.Equal(625, x, 3);
        Assert.Equal(330, y, 3);
    }

    [Fact]
    public void APinch_TeachesTheSpot_ThatThenMovesAndTurnsWithTheHand()
    {
        var spot = new HandPinchSpot();
        var pinched = Hand(pinchAt: new PointF(610, 320));

        var (x, y) = spot.Locate(pinched, pinched: true);

        Assert.Equal(610, x, 3);
        Assert.Equal(320, y, 3);

        // open hand 100 px to the right: the spot keeps its place on the hand
        (x, y) = spot.Locate(Hand(dx: 100), pinched: false);
        Assert.Equal(710, x, 3);
        Assert.Equal(320, y, 3);

        // the same hand turned 90° (fingers to the right): the spot turns with it
        (x, y) = spot.Locate(Rotate90(Hand()), pinched: false);
        var knuckle = Rotate90(Hand()).Landmarks[HandJoint.IndexBase];
        Assert.Equal(knuckle.X + 40, x, 3); // 40 px along the fingers
        Assert.Equal(knuckle.Y - 15, y, 3); // 15 px towards the thumb
    }

    [Fact]
    public void LaterPinches_MoveTheSpotGradually_AndAWeakHandTeachesNothing()
    {
        var spot = new HandPinchSpot();
        spot.Locate(Hand(pinchAt: new PointF(610, 320)), pinched: true);

        spot.Locate(Hand(pinchAt: new PointF(660, 320)) with { Weak = true }, pinched: true);
        var (x, _) = spot.Locate(Hand(pinchAt: new PointF(660, 320)), pinched: true);

        Assert.Equal(610 + HandPinchSpot.Learning * 50, x, 3);
    }

    [Fact]
    public void LeftAndRightHands_LearnTheirOwnSpot()
    {
        var spot = new HandPinchSpot();
        spot.Locate(Hand(pinchAt: new PointF(610, 320)), pinched: true); // right hand

        var (x, y) = spot.Locate(Hand(right: false), pinched: false);

        Assert.Equal(625, x, 3);
        Assert.Equal(330, y, 3);
    }

    [Fact]
    public void BuildAll_PutsTheSpotAtThePointer()
    {
        var calibration = new HandCalibration(3.0 / 1919, 0, 0.5 - 640 * 3.0 / 1919, 0, 3.0 / 1199, 0.5 - 360 * 3.0 / 1199);
        var hand = Hand();

        var outline = HandOutline.BuildAll([hand], calibration, new Rectangle(0, 0, 1920, 1200), new Point(900, 500), [(HandGesture.Pinch, true)], 100, [(625f, 330f)])[0];

        // the knuckle is half a drawn palm (50 px) below the pointer
        Assert.Equal(900, outline.Joints[HandJoint.IndexBase].X, 3);
        Assert.Equal(550, outline.Joints[HandJoint.IndexBase].Y, 3);
    }

    /// <summary>An open hand in the middle of a 1280×720 camera picture, fingers up, thumb on the left, wrist → knuckle 60 px.</summary>
    private static HandResult Hand(float dx = 0, PointF? pinchAt = null, bool right = true)
    {
        float cx = 640 + dx, cy = 360;
        var p = new HandPoint[HandJoint.Count];
        p[0] = new(cx, cy + 60, 0);
        p[1] = new(cx - 18, cy + 42, 0);
        p[2] = new(cx - 30, cy + 24, 0);
        p[3] = new(cx - 39, cy + 9, 0);
        p[4] = new(cx - 45, cy - 3, 0);
        float[] xs = [-15, 0, 13, 25];
        for (int f = 0; f < 4; f++)
        {
            int j = 5 + 4 * f;
            p[j] = new(cx + xs[f], cy, 0);
            p[j + 1] = new(cx + xs[f], cy - 24, 0);
            p[j + 2] = new(cx + xs[f], cy - 39, 0);
            p[j + 3] = new(cx + xs[f], cy - 51, 0);
        }

        if (pinchAt is { } at)
        {
            p[HandJoint.ThumbTip] = new(at.X - 2, at.Y, 0);
            p[HandJoint.IndexTip] = new(at.X + 2, at.Y, 0);
        }

        return new HandResult(p, 0.99f, right ? 0.9f : 0.1f, new RotatedRect(cx, cy, 200, 0), false, 0);
    }

    /// <summary>The hand turned 90° clockwise in the picture around (640, 360): fingers point right, thumb up.</summary>
    private static HandResult Rotate90(HandResult hand) => hand with
    {
        Landmarks = [.. hand.Landmarks.Select(q => new HandPoint(640 - (q.Y - 360), 360 + (q.X - 640), q.Z))],
    };
}
