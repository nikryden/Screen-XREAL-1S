namespace XrealScreen.Core.Gaming;

/// <summary>Presses and releases keys and mouse buttons (SendInput in the app, a recorder in tests).</summary>
public interface IGameInputSink
{
    /// <summary>Presses (<paramref name="down"/>) or releases <paramref name="binding"/>; false when Windows refused it.</summary>
    bool Send(GameBinding binding, bool down);
}

/// <summary>
/// Turns game commands into key and button presses through a <see cref="GameProfile"/> (ADR-0017).
/// Keeps what is <em>wanted</em> (held commands, running taps) apart from what is <em>pressed</em>, and
/// <see cref="Sync"/> makes the second follow the first: while the game does not have focus nothing is
/// pressed, and held keys come back when it has. Not thread-safe: use it from one loop.
/// </summary>
public sealed class GameInput
{
    private readonly IGameInputSink _sink;
    private readonly Func<bool> _hasFocus;
    private readonly HashSet<GameCommand> _holds = [];
    private readonly Dictionary<GameBinding, long> _taps = [];
    private readonly HashSet<GameBinding> _pressed = [];
    private readonly HashSet<GameBinding> _wanted = [];
    private readonly List<GameBinding> _scratch = [];
    private GameProfile _profile;
    private int _favourite = -1;

    /// <param name="hasFocus">True while the game may get input (e.g. its window has focus); default always.</param>
    public GameInput(GameProfile profile, IGameInputSink sink, Func<bool>? hasFocus = null)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _hasFocus = hasFocus ?? (() => true);
    }

    /// <summary>How long a tap holds its key.</summary>
    public int TapMilliseconds { get; init; } = 60;

    /// <summary>Presses Windows refused (e.g. the game runs as administrator and this app does not).</summary>
    public long Refused { get; private set; }

    /// <summary>The profile; changing it releases everything first.</summary>
    public GameProfile Profile
    {
        get => _profile;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ReleaseAll();
            _profile = value;
            _favourite = -1;
        }
    }

    /// <summary>Commands currently held (wanted; pressed only while the game has focus).</summary>
    public IReadOnlyCollection<GameCommand> Held => _holds;

    public bool IsHeld(GameCommand command) => _holds.Contains(command);

    /// <summary>Holds or releases <paramref name="command"/> and syncs.</summary>
    public void SetHeld(GameCommand command, bool held, long nowMs)
    {
        bool changed = held ? _holds.Add(command) : _holds.Remove(command);
        if (changed)
        {
            Sync(nowMs);
        }
    }

    /// <summary>Presses <paramref name="command"/> for <see cref="TapMilliseconds"/>; ignored without focus.</summary>
    public void Tap(GameCommand command, long nowMs) => TapBinding(_profile.Resolve(command), nowMs);

    /// <summary>
    /// Taps the next (<paramref name="step"/> = 1) or previous (−1) favourite key, cycling through
    /// <see cref="GameProfile.Favourites"/>. Returns the key tapped, or null when there are none.
    /// </summary>
    public string? CycleFavourite(int step, long nowMs)
    {
        var list = _profile.Favourites;
        if (list.Count == 0 || step == 0)
        {
            return null;
        }

        _favourite = _favourite < 0
            ? (step > 0 ? 0 : list.Count - 1)
            : (((_favourite + step) % list.Count) + list.Count) % list.Count;
        string name = list[_favourite];
        if (GameBinding.TryParse(name, out var binding))
        {
            TapBinding(binding, nowMs);
        }

        return name;
    }

    /// <summary>Ends due taps and makes the pressed keys match the wanted ones (nothing without focus). Call every loop.</summary>
    public void Sync(long nowMs)
    {
        _scratch.Clear();
        foreach (var (binding, due) in _taps)
        {
            if (nowMs >= due)
            {
                _scratch.Add(binding);
            }
        }

        foreach (var binding in _scratch)
        {
            _taps.Remove(binding);
        }

        _wanted.Clear();
        if (_hasFocus())
        {
            foreach (var command in _holds)
            {
                var binding = _profile.Resolve(command);
                if (!binding.IsNone)
                {
                    _wanted.Add(binding);
                }
            }

            _wanted.UnionWith(_taps.Keys);
        }
        else
        {
            _taps.Clear(); // a tap while away is dropped, not delayed
        }

        _scratch.Clear();
        _scratch.AddRange(_pressed.Where(b => !_wanted.Contains(b)));
        foreach (var binding in _scratch)
        {
            _sink.Send(binding, down: false);
            _pressed.Remove(binding);
        }

        foreach (var binding in _wanted)
        {
            if (_pressed.Add(binding) && !_sink.Send(binding, down: true))
            {
                Refused++;
            }
        }
    }

    /// <summary>Releases every key and button and forgets holds and taps (stop, lost tracking, hotkey off).</summary>
    public void ReleaseAll()
    {
        _holds.Clear();
        _taps.Clear();
        foreach (var binding in _pressed)
        {
            _sink.Send(binding, down: false);
        }

        _pressed.Clear();
    }

    private void TapBinding(GameBinding binding, long nowMs)
    {
        if (binding.IsNone || !_hasFocus())
        {
            return;
        }

        if (_pressed.Contains(binding) && !_taps.ContainsKey(binding))
        {
            return; // held by a command: a tap would release it
        }

        _taps[binding] = nowMs + TapMilliseconds;
        Sync(nowMs);
    }
}
