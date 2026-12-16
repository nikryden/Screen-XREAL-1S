using System.Drawing;
using XrealScreen.Host.Hands;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Tests;

public class HandOutlineTests
{
    private static readonly Rectangle Area = new(1000, 0, 1920, 1200);

    // 3 area pixels per camera pixel both ways, camera centre (640, 360) -> area centre
    private static readonly HandCalibration Calibration = new(3.0 / 1919, 0, 0.5 - 640 * 3.0 / 1919, 0, 3.0 / 1199, 0.5 - 360 * 3.0 / 1199);

    [Fact]
    public void Build_AtThePointer_PutsTheIndexKnuckleThere_AndSizesThePalm()
    {
        var outline = HandOutline.Build(Hand(), Calibration, Area, new Point(1500, 600), HandGesture.Open, pressed: false, palmLength: 100)!;

        Assert.Equal(1500, outline.Joints[HandJoint.IndexBase].X, 3);
        Assert.Equal(600, outline.Joints[HandJoint.IndexBase].Y, 3);
        Assert.Equal(100, Distance(outline.Joints[HandJoint.Wrist], outline.Joints[HandJoint.MiddleBase]), 1);
        Assert.True(outline.Joints[HandJoint.Wrist].Y > outline.Joints[HandJoint.MiddleTip].Y); // fingers still point up
        Assert.Equal(10, outline.FingerRadius, 3);
        Assert.True(outline.DrivesPointer);
    }

    [Fact]
    public void Build_WithoutThePointer_UsesTheCalibration()
    {
        var hand = Hand();
        var knuckle = hand.Landmarks[HandJoint.IndexBase];
        var (u, v) = Calibration.Map(knuckle.X, knuckle.Y);

        var outline = HandOutline.Build(hand, Calibration, Area, null, HandGesture.Relaxed, pressed: false, palmLength: 100)!;

        Assert.Equal(Area.X + u * (Area.Width - 1), outline.Joints[HandJoint.IndexBase].X, 2);
        Assert.Equal(Area.Y + v * (Area.Height - 1), outline.Joints[HandJoint.IndexBase].Y, 2);
        Assert.False(outline.DrivesPointer);
    }

    [Fact]
    public void BuildAll_TwoHandsTouching_StayTouching_AtTheShapeScale()
    {
        // second hand 70 camera px to the right: its thumb side meets the first hand's little finger
        var first = Hand();
        var second = Hand(dx: 70);

        var outlines = HandOutline.BuildAll([first, second], Calibration, Area, new Point(1500, 600), [(HandGesture.Open, false), (HandGesture.Open, false)], palmLength: 100);

        Assert.Equal(2, outlines.Count);
        // gap at the shape scale (100 px palm / 60 camera px), not the pointer's 3 px per camera px (210 px)
        float gap = outlines[1].Joints[HandJoint.IndexBase].X - outlines[0].Joints[HandJoint.IndexBase].X;
        Assert.Equal(70 * 100f / 60, gap, 1);
        Assert.Equal(1500, outlines[0].Joints[HandJoint.IndexBase].X, 3);
        Assert.True(outlines[0].DrivesPointer);
        Assert.False(outlines[1].DrivesPointer);
    }

    [Fact]
    public void BuildAll_ApartBetweenTwoAndThreeHandSizes_TheExtraDistanceMovesAtThePointerGain()
    {
        // 150 camera px apart (2.5 hand sizes): 120 px at the shape scale (100/60), 30 px at 3 px each, then a quarter
        // of the way (30 of 120 px) over to where the calibration puts the hand (knuckle x 775 -> 3·775 + 39.5)
        var outlines = HandOutline.BuildAll([Hand(), Hand(dx: 150)], Calibration, Area, new Point(1100, 600), [(HandGesture.Open, false), (HandGesture.Open, false)], palmLength: 100);

        float relative = 1100 + 120 * 100f / 60 + 30 * 3, own = 3 * 775 + 39.5f;
        Assert.Equal(relative + 0.25f * (own - relative), outlines[1].Joints[HandJoint.IndexBase].X, 1);
    }

    [Fact]
    public void BuildAll_FarApart_TheOtherHandSitsWhereTheCalibrationPutsIt_HoweverThePointerHandMoves()
    {
        // 400 camera px apart: the far hand's knuckle (x 1025) at 3·1025 + 39.5, wherever the pointer is
        foreach (var (pointer, dx) in new[] { (new Point(1100, 600), 0f), (new Point(1105, 600), 5f) })
        {
            var outlines = HandOutline.BuildAll([Hand(dx), Hand(dx: 400)], Calibration, Area, pointer, [(HandGesture.Open, false), (HandGesture.Open, false)], palmLength: 100);

            Assert.Equal(3 * 1025 + 39.5f, outlines[1].Joints[HandJoint.IndexBase].X, 1);
            Assert.Equal(3 * 360 - 480.5f, outlines[1].Joints[HandJoint.IndexBase].Y, 1);
            // the far hand keeps its own size
            Assert.Equal(100, Distance(outlines[1].Joints[HandJoint.Wrist], outlines[1].Joints[HandJoint.MiddleBase]), 1);
        }
    }

    [Fact]
    public void Build_MirroredCalibration_MirrorsTheHand()
    {
        var mirrored = Calibration with { A = -Calibration.A, C = 1 - Calibration.C };

        var outline = HandOutline.Build(Hand(), mirrored, Area, new Point(1500, 600), HandGesture.Open, false, 100)!;

        // the thumb is on the left in the camera, so on the right after mirroring
        Assert.True(outline.Joints[HandJoint.ThumbTip].X > outline.Joints[HandJoint.Wrist].X);
    }

    [Fact]
    public void Build_DegenerateCalibration_ReturnsNull() =>
        Assert.Null(HandOutline.Build(Hand(), new HandCalibration(0, 0, 0.5, 0, 0, 0.5), Area, null, HandGesture.Open, false, 100));

    [Theory]
    [InlineData(HandSide.Right, HandGesture.Pinch, "R · Pinch")]
    [InlineData(HandSide.Left, HandGesture.Relaxed, "L")]
    public void Label_ShowsSideAndGesture(HandSide side, HandGesture gesture, string expected) =>
        Assert.Equal(expected, new HandOutline(new PointF[21], 10, side, gesture, false, false).Label);

    [Fact]
    public void Draw_WhiteEdge_FaintInside_ClearOutside()
    {
        var outline = HandOutline.Build(Hand(), Calibration, Area, new Point(1500, 600), HandGesture.Open, false, 100)!;

        using var bitmap = HandOutlineRenderer.Draw(outline, Area, out var at)!;

        // index finger: a vertical bone from knuckle (5) to middle joint (6), radius 10; its thumb side is free
        var a = outline.Joints[5];
        var b = outline.Joints[6];
        float midX = (a.X + b.X) / 2 - at.X, midY = (a.Y + b.Y) / 2 - at.Y;
        var inside = bitmap.GetPixel((int)midX, (int)midY);
        var edge = bitmap.GetPixel((int)MathF.Round(midX - outline.FingerRadius - 1.5f), (int)midY);
        var outside = bitmap.GetPixel(0, 0);

        Assert.InRange(inside.A, 30, 70);
        Assert.True(edge.A > 150, $"edge alpha {edge.A}");
        Assert.Equal(255, edge.R);
        Assert.Equal(0, outside.A);
    }

    [Fact]
    public void Draw_OutsideTheArea_ReturnsNull()
    {
        var outline = HandOutline.Build(Hand(), Calibration, Area, new Point(-3000, 600), HandGesture.Open, false, 100)!;

        Assert.Null(HandOutlineRenderer.Draw(outline, Area, out _));
    }

    [Fact]
    public void Draw_ClipsToTheArea()
    {
        var outline = HandOutline.Build(Hand(), Calibration, Area, new Point(Area.X + 5, 600), HandGesture.Open, false, 100)!;

        using var bitmap = HandOutlineRenderer.Draw(outline, Area, out var at)!;

        Assert.Equal(Area.X, at.X);
        Assert.True(at.X + bitmap.Width <= Area.Right);
    }

    /// <summary>An open right hand in the middle of a 1280×720 camera picture, fingers up, wrist → knuckle 60 px.</summary>
    private static HandResult Hand(float dx = 0)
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

        return new HandResult(p, 0.99f, 0.9f, new RotatedRect(cx, cy, 200, 0), false, 0);
    }

    private static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
