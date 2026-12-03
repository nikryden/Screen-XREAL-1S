using XrealScreen.Vision.Hands;

namespace XrealScreen.Host.Hands;

/// <summary>
/// Where a hand's thumb and index tips meet, as a camera point that moves with the hand (M9 E11). The pointer follows
/// the index knuckle, which barely moves while pinching; drawing the hand outline with this spot at the pointer puts the
/// pinch ring on the pointer, so the click lands where the ring is (user, 2026-12-03: the pointer sat in the middle of
/// the hand, which made it hard to click on the right place).
/// </summary>
/// <remarks>
/// The spot is kept in the hand's own frame: from the index knuckle, along the wrist → middle-knuckle direction and
/// across it, in hand sizes. Each pinch teaches it (per left/right hand); before the first pinch a typical spot is used.
/// </remarks>
public sealed class HandPinchSpot
{
    /// <summary>Default spot before the first pinch: this many hand sizes beyond the index knuckle [hypothesis].</summary>
    public const float DefaultAlong = 0.5f;

    /// <summary>Part of each pinched frame's measurement that is taken over (the rest is the spot so far).</summary>
    public const float Learning = 0.2f;

    private readonly (float Along, float Across)?[] _learned = new (float, float)?[2];

    /// <summary>The spot in camera pixels for this hand; <paramref name="pinched"/> frames teach it first.</summary>
    public (float X, float Y) Locate(HandResult hand, bool pinched)
    {
        ArgumentNullException.ThrowIfNull(hand);
        var wrist = hand.Landmarks[HandJoint.Wrist];
        var middle = hand.Landmarks[HandJoint.MiddleBase];
        var knuckle = hand.Landmarks[HandJoint.IndexBase];
        float ux = middle.X - wrist.X, uy = middle.Y - wrist.Y;
        float size = MathF.Sqrt(ux * ux + uy * uy);
        if (!(size > 0))
        {
            return (knuckle.X, knuckle.Y);
        }

        ux /= size;
        uy /= size;
        float px = -uy, py = ux; // across the hand
        int side = (int)hand.Side;
        if (pinched && !hand.Weak)
        {
            var (x, y) = hand.PinchPoint;
            float dx = x - knuckle.X, dy = y - knuckle.Y;
            (float Along, float Across) seen = ((dx * ux + dy * uy) / size, (dx * px + dy * py) / size);
            _learned[side] = _learned[side] is { } old
                ? (old.Along + Learning * (seen.Along - old.Along), old.Across + Learning * (seen.Across - old.Across))
                : seen;
        }

        var (along, across) = _learned[side] ?? (DefaultAlong, 0f);
        return (knuckle.X + size * (along * ux + across * px), knuckle.Y + size * (along * uy + across * py));
    }

    /// <summary>Forgets what the pinches taught.</summary>
    public void Reset() => Array.Clear(_learned);
}
