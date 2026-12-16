using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>
/// One hand as drawn in the glasses (M9, ADR-0016 "Hand outlines"): its 21 joints in virtual-desktop pixels. All hands
/// of a frame share one placement: the first hand's pinch spot (<see cref="HandPinchSpot"/>) or index knuckle at the
/// pointer, everything else at one hand-sized
/// scale around it, so hands that touch in the camera touch in the glasses. Hand control's calibration moves the pointer
/// several screen pixels per camera pixel, so the outlines keep the calibration's direction but not its scale.
/// </summary>
/// <param name="Joints">21 joints in virtual-desktop pixels (MediaPipe order).</param>
/// <param name="FingerRadius">Half a finger's width in pixels.</param>
/// <param name="Pressed">The hand holds the button down (pointer hand) or pinches (other hand).</param>
/// <param name="DrivesPointer">This hand moves the pointer.</param>
public sealed record HandOutline(PointF[] Joints, float FingerRadius, HandSide Side, HandGesture Gesture, bool Pressed, bool DrivesPointer)
{
    /// <summary>Default wrist → middle-finger knuckle length as a part of the target area's height.</summary>
    public const float DefaultPalmFraction = 0.09f;

    /// <summary>
    /// Up to this many hand sizes (wrist → middle knuckle) apart in the camera, the gap between two hands is drawn at the
    /// shape scale; farther apart, the extra distance moves at the pointer's gain, and over one more such distance the
    /// other hand moves over to where the calibration puts it.
    /// </summary>
    public const float NearDistance = 2f;

    /// <summary>1 = normal; less for a weak (unsure) hand or one that fades out after it was lost.</summary>
    public float Opacity { get; init; } = 1f;

    /// <summary>Places one hand; see <see cref="BuildAll"/>.</summary>
    public static HandOutline? Build(HandResult hand, HandCalibration calibration, Rectangle area, Point? pointerAt, HandGesture gesture, bool pressed, float palmLength) =>
        BuildAll([hand], calibration, area, pointerAt, [(gesture, pressed)], palmLength) is [var one] ? one : null;

    /// <summary>
    /// Places the hands of one frame in <paramref name="area"/>. The first hand's spot (see <paramref name="spots"/>; the index knuckle hand control
    /// follows) goes to <paramref name="pointerAt"/> when given, otherwise to where <paramref name="calibration"/> maps
    /// it. The other hands keep their camera offset from it: at the shape scale while they are near (touching hands
    /// touch; user, 2026-12-02: they were ~10 cm apart when each hand was placed by the calibration), and at the
    /// pointer's gain beyond <see cref="NearDistance"/> hand sizes, so each hand can reach the whole area. Farther than
    /// twice that, a hand sits where the calibration puts it, so it no longer moves when only the pointer hand does.
    /// </summary>
    /// <param name="states">Gesture and pressed state per hand, in the order of <paramref name="hands"/>.</param>
    /// <param name="palmLength">Wrist → middle-finger knuckle length in pixels for a hand of average size in this frame.</param>
    /// <param name="spots">
    /// Camera point of each hand that stands for the pointer (the pinch spot, <see cref="HandPinchSpot"/>, so the pinch
    /// ring is drawn on the pointer); null = the index knuckle the pointer follows.
    /// </param>
    /// <returns>Empty when there are no hands or the calibration or the hands have no size.</returns>
    public static IReadOnlyList<HandOutline> BuildAll(IReadOnlyList<HandResult> hands, HandCalibration calibration, Rectangle area, Point? pointerAt, IReadOnlyList<(HandGesture Gesture, bool Pressed)> states, float palmLength, IReadOnlyList<(float X, float Y)>? spots = null)
    {
        ArgumentNullException.ThrowIfNull(hands);
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(states);
        if (hands.Count == 0)
        {
            return [];
        }

        var (ax, ay) = Spot(hands, spots, 0);
        float w = Math.Max(1, area.Width - 1), h = Math.Max(1, area.Height - 1);
        PointF anchor;
        if (pointerAt is { } p)
        {
            anchor = p;
        }
        else
        {
            var (u, v) = calibration.Map(ax, ay);
            anchor = new PointF(area.X + (float)u * w, area.Y + (float)v * h);
        }

        // linear part of the calibration in pixels per camera pixel; its mean gain is removed so only direction stays
        float l00 = (float)calibration.A * w, l01 = (float)calibration.B * w;
        float l10 = (float)calibration.D * h, l11 = (float)calibration.E * h;
        float gain = MathF.Sqrt(MathF.Abs(l00 * l11 - l01 * l10));
        float handSize = hands.Average(Size3D);
        if (!(gain > 0) || !(handSize > 0) || !float.IsFinite(anchor.X) || !float.IsFinite(anchor.Y))
        {
            return [];
        }

        // one shape scale for all hands: a nearer (bigger) hand is drawn bigger
        float k = palmLength / (gain * handSize);
        float near = NearDistance * handSize;
        var outlines = new List<HandOutline>(hands.Count);
        for (int i = 0; i < hands.Count; i++)
        {
            var hand = hands[i];
            var (hx, hy) = Spot(hands, spots, i);

            // where this hand's spot goes: near the first hand at the shape scale (touching hands touch), the camera
            // distance beyond NearDistance hand sizes at the pointer's full gain, so each hand can still cover the whole
            // area without leaving the camera (user, 2026-12-02: the second hand vanished after a short move)
            float ox = hx - ax, oy = hy - ay;
            float d = MathF.Sqrt(ox * ox + oy * oy);
            float f = d <= near ? k : (k * near + (d - near)) / d;
            var at = new PointF(anchor.X + f * (l00 * ox + l01 * oy), anchor.Y + f * (l10 * ox + l11 * oy));

            // far away: where the calibration puts the hand itself. The pointer follows a slow hand at a fraction
            // (precision zone), so a far hand placed from the pointer slid the other way whenever the pointer hand
            // moved slowly or shook (user 2026-12-03: a little choppy with two hands in view)
            float blend = Math.Clamp((d - near) / near, 0f, 1f);
            if (blend > 0)
            {
                var (hu, hv) = calibration.Map(hx, hy);
                at = new PointF(at.X + blend * (area.X + (float)hu * w - at.X), at.Y + blend * (area.Y + (float)hv * h - at.Y));
            }

            var joints = new PointF[hand.Landmarks.Length];
            for (int j = 0; j < joints.Length; j++)
            {
                float dx = hand.Landmarks[j].X - hx, dy = hand.Landmarks[j].Y - hy;
                joints[j] = new PointF(at.X + k * (l00 * dx + l01 * dy), at.Y + k * (l10 * dx + l11 * dy));
            }

            var (gesture, pressed) = i < states.Count ? states[i] : (HandGesture.Relaxed, false);
            outlines.Add(new HandOutline(joints, palmLength * 0.10f, hand.Side, gesture, pressed, i == 0 && pointerAt is not null));
        }

        return outlines;
    }

    private static (float X, float Y) Spot(IReadOnlyList<HandResult> hands, IReadOnlyList<(float X, float Y)>? spots, int i) =>
        spots is not null && i < spots.Count ? spots[i] : HandPointer.Anchor(hands[i]);

    /// <summary>Wrist → middle-finger knuckle in 3D: turning the hand towards the camera does not blow the outline up.</summary>
    private static float Size3D(HandResult hand)
    {
        var wrist = hand.Landmarks[HandJoint.Wrist];
        var knuckle = hand.Landmarks[HandJoint.MiddleBase];
        return MathF.Sqrt((knuckle.X - wrist.X) * (knuckle.X - wrist.X) + (knuckle.Y - wrist.Y) * (knuckle.Y - wrist.Y) + (knuckle.Z - wrist.Z) * (knuckle.Z - wrist.Z));
    }

    /// <summary>Short label, e.g. "R · Pinch".</summary>
    public string Label => (Side == HandSide.Right ? "R" : "L") + Gesture switch
    {
        HandGesture.Open => " · Open",
        HandGesture.Point => " · Point",
        HandGesture.Pinch => " · Pinch",
        HandGesture.Fist => " · Fist",
        _ => "",
    };
}

/// <summary>Draws a <see cref="HandOutline"/> as a white outline with a faint fill (black is see-through in the glasses).</summary>
public static class HandOutlineRenderer
{
    /// <summary>Accent for a pinch or a held button.</summary>
    public static readonly Color Accent = Color.FromArgb(79, 195, 247);

    /// <summary>Outline width in pixels.</summary>
    internal const float Edge = 3f;

    private const byte EdgeAlpha = 240;
    private const byte FillAlpha = 46;
    private const byte PressedFillAlpha = 96;

    // finger bones (thumb first); the palm is drawn as a polygon
    private static readonly (int A, int B, float Width)[] FingerBones =
    [
        (1, 2, 1.1f), (2, 3, 1.05f), (3, 4, 1f),
        (5, 6, 1f), (6, 7, 0.95f), (7, 8, 0.9f),
        (9, 10, 1f), (10, 11, 0.95f), (11, 12, 0.9f),
        (13, 14, 0.95f), (14, 15, 0.9f), (15, 16, 0.85f),
        (17, 18, 0.85f), (18, 19, 0.8f), (19, 20, 0.75f),
    ];

    private static readonly int[] Palm = [0, 1, 2, 5, 9, 13, 17];

    /// <summary>
    /// Draws the outline, clipped to <paramref name="clip"/> (virtual-desktop pixels). Returns null when nothing of it is
    /// inside; otherwise a 32-bit ARGB bitmap whose top-left corner belongs at <paramref name="location"/>.
    /// </summary>
    public static Bitmap? Draw(HandOutline hand, Rectangle clip, out Point location)
    {
        ArgumentNullException.ThrowIfNull(hand);
        location = Point.Empty;
        float r = hand.FingerRadius;
        float pad = r * 1.2f + Edge + 2;
        float minX = hand.Joints.Min(p => p.X) - pad, maxX = hand.Joints.Max(p => p.X) + pad;
        float minY = hand.Joints.Min(p => p.Y) - pad, maxY = hand.Joints.Max(p => p.Y) + pad;
        using var font = new Font("Segoe UI Semibold", Math.Max(9f, r * 1.3f), GraphicsUnit.Pixel);
        var wrist = hand.Joints[HandJoint.Wrist];
        var labelAt = new PointF(wrist.X, wrist.Y + r * 2.2f);
        maxY = Math.Max(maxY, labelAt.Y + font.Height + 2);
        minX = Math.Min(minX, labelAt.X - font.Height * 3);
        maxX = Math.Max(maxX, labelAt.X + font.Height * 3);
        var bounds = Rectangle.Intersect(Rectangle.FromLTRB((int)MathF.Floor(minX), (int)MathF.Floor(minY), (int)MathF.Ceiling(maxX), (int)MathF.Ceiling(maxY)), clip);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        location = bounds.Location;
        var local = hand.Joints.Select(p => new PointF(p.X - bounds.X, p.Y - bounds.Y)).ToArray();
        using var outer = DrawMask(bounds.Size, local, r, Edge);
        using var inner = DrawMask(bounds.Size, local, r, 0);
        var result = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        Color fill = hand.Pressed ? Accent : Color.White;
        float opacity = Math.Clamp(hand.Opacity, 0f, 1f);
        Combine(outer, inner, result, hand.Pressed ? PressedFillAlpha : FillAlpha, fill, opacity);

        using var g = Graphics.FromImage(result);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias; // ClearType would lose the alpha
        if (hand.Gesture == HandGesture.Pinch || hand.Pressed)
        {
            var thumb = local[HandJoint.ThumbTip];
            var index = local[HandJoint.IndexTip];
            float d = r * (hand.Pressed ? 1.3f : 0.9f);
            using var dot = new SolidBrush(Color.FromArgb((int)(255 * opacity), Accent));
            g.FillEllipse(dot, (thumb.X + index.X) / 2 - d, (thumb.Y + index.Y) / 2 - d, 2 * d, 2 * d);
        }

        using var text = new SolidBrush(Color.FromArgb((int)(EdgeAlpha * opacity), Color.White));
        using var format = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString(hand.Label, font, text, labelAt.X - bounds.X, labelAt.Y - bounds.Y, format);
        return result;
    }

    /// <summary>The hand's shape grown by <paramref name="grow"/> pixels, opaque white on transparent.</summary>
    private static Bitmap DrawMask(Size size, PointF[] joints, float radius, float grow)
    {
        var mask = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(mask);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Color.White);
        var palm = PalmPolygon(joints, radius);
        g.FillPolygon(brush, palm);
        if (grow > 0)
        {
            using var rim = new Pen(Color.White, 2 * grow) { LineJoin = LineJoin.Round };
            g.DrawPolygon(rim, palm);
        }

        foreach (var (a, b, width) in FingerBones)
        {
            using var pen = new Pen(Color.White, 2 * (radius * width + grow)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, joints[a], joints[b]);
        }

        return mask;
    }

    /// <summary>
    /// Palm: the wrist becomes two points across the hand (a wrist is not a point), then the thumb base, the web of the
    /// thumb and the four knuckles.
    /// </summary>
    internal static PointF[] PalmPolygon(PointF[] joints, float radius)
    {
        var wrist = joints[HandJoint.Wrist];
        var knuckle = joints[HandJoint.MiddleBase];
        float dx = knuckle.X - wrist.X, dy = knuckle.Y - wrist.Y;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        float half = radius * 1.8f;
        var (px, py) = length > 0 ? (-dy / length * half, dx / length * half) : (half, 0f);
        // the side towards the thumb base first, so the polygon does not cross itself
        var thumb = joints[1];
        if ((thumb.X - wrist.X) * px + (thumb.Y - wrist.Y) * py < 0)
        {
            (px, py) = (-px, -py);
        }

        var points = new List<PointF> { new(wrist.X + px, wrist.Y + py) };
        points.AddRange(Palm.Skip(1).Select(j => joints[j]));
        points.Add(new PointF(wrist.X - px, wrist.Y - py));
        return [.. points];
    }

    /// <summary>Outline = grown shape minus shape (white); inside = <paramref name="fill"/> at <paramref name="fillAlpha"/>.</summary>
    private static unsafe void Combine(Bitmap outer, Bitmap inner, Bitmap result, byte fillAlpha, Color fill, float opacity)
    {
        var rect = new Rectangle(0, 0, result.Width, result.Height);
        var o = outer.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var i = inner.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var d = result.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < rect.Height; y++)
            {
                byte* po = (byte*)o.Scan0 + y * o.Stride;
                byte* pi = (byte*)i.Scan0 + y * i.Stride;
                uint* pd = (uint*)((byte*)d.Scan0 + y * d.Stride);
                for (int x = 0; x < rect.Width; x++)
                {
                    float shape = pi[4 * x + 3] / 255f;
                    float edge = Math.Max(0, po[4 * x + 3] / 255f - shape) * EdgeAlpha * opacity;
                    float inside = shape * fillAlpha * opacity;
                    float a = edge + inside;
                    if (a < 0.5f)
                    {
                        pd[x] = 0;
                        continue;
                    }

                    // straight (not premultiplied) colour: edge white mixed with the fill colour by their alpha
                    uint R = (uint)((edge * 255 + inside * fill.R) / a), G = (uint)((edge * 255 + inside * fill.G) / a), B = (uint)((edge * 255 + inside * fill.B) / a);
                    pd[x] = ((uint)Math.Min(255, a + 0.5f) << 24) | (R << 16) | (G << 8) | B;
                }
            }
        }
        finally
        {
            result.UnlockBits(d);
            inner.UnlockBits(i);
            outer.UnlockBits(o);
        }
    }
}
