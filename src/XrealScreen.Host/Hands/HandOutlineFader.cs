namespace XrealScreen.Host.Hands;

/// <summary>
/// Keeps a lost hand's last outline on screen for a moment, fading out, instead of letting it blink away (user,
/// 2026-12-02: the hand vanished when turned on its side). A hand that the tracker finds again gets a new track id;
/// then the faded copy goes at once, so the same hand is never drawn twice.
/// </summary>
public sealed class HandOutlineFader
{
    /// <summary>How long a lost hand stays visible.</summary>
    public int FadeMilliseconds { get; init; } = 300;

    /// <summary>Opacity of a weak hand and the start of a fading one.</summary>
    public const float WeakOpacity = 0.5f;

    private const int MaxShown = 2;
    private readonly Dictionary<int, (HandOutline Outline, long SeenMs)> _last = [];

    /// <summary>The outlines to draw now: the current hands, then lost hands that are still fading.</summary>
    public IReadOnlyList<HandOutline> Update(IReadOnlyList<(int TrackId, HandOutline Outline)> current, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(current);
        bool newHand = current.Any(c => !_last.ContainsKey(c.TrackId));
        var shown = current.Select(c => c.Outline).ToList();
        var currentIds = current.Select(c => c.TrackId).ToHashSet();
        foreach (var (id, (outline, seen)) in _last.ToList())
        {
            long age = nowMs - seen;
            if (currentIds.Contains(id))
            {
                continue;
            }

            if (newHand || age >= FadeMilliseconds || shown.Count >= MaxShown)
            {
                _last.Remove(id);
                continue;
            }

            shown.Add(outline with { Opacity = WeakOpacity * (1 - (float)age / FadeMilliseconds) });
        }

        foreach (var (id, outline) in current)
        {
            _last[id] = (outline, nowMs);
        }

        return shown;
    }

    public void Reset() => _last.Clear();
}
