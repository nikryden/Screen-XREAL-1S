using System.Collections.Frozen;
using System.Globalization;

namespace XrealScreen.Core.Gaming;

/// <summary>What a body move or hand gesture asks the game to do (ADR-0017). A profile binds each to a key or button.</summary>
public enum GameCommand
{
    MoveForward,
    MoveBack,
    StrafeLeft,
    StrafeRight,
    Sprint,
    Jump,
    Sneak,
    Activate,
    DrawWeapon,
    Shout,
    Map,
    Menu,

    /// <summary>Left hand: spell charge / cast, block (Skyrim: left mouse button).</summary>
    LeftHand,

    /// <summary>Right hand: attack (Skyrim: right mouse button).</summary>
    RightHand,
}

/// <summary>Mouse buttons a binding can press.</summary>
public enum GameMouseButton
{
    None,
    Left,
    Right,
    Middle,
}

/// <summary>
/// One physical input: a keyboard key by scan code (layout independent, what DirectInput games read) or a
/// mouse button. Written as a name: <c>W</c>, <c>Space</c>, <c>LeftAlt</c>, <c>1</c>, <c>MouseLeft</c>.
/// </summary>
public readonly record struct GameBinding(ushort ScanCode, GameMouseButton Button)
{
    private static readonly FrozenDictionary<string, ushort> Keys =
        KeyTable().ToFrozenDictionary(k => k.Name.ToUpperInvariant(), k => k.Scan, StringComparer.Ordinal);

    private static readonly FrozenDictionary<ushort, string> Names = KeyTable().ToFrozenDictionary(k => k.Scan, k => k.Name);

    public bool IsMouse => Button != GameMouseButton.None;

    public bool IsNone => ScanCode == 0 && Button == GameMouseButton.None;

    public static GameBinding Key(ushort scanCode) => new(scanCode, GameMouseButton.None);

    public static GameBinding Mouse(GameMouseButton button) => new(0, button);

    /// <exception cref="FormatException">Unknown name.</exception>
    public static GameBinding Parse(string name) =>
        TryParse(name, out var binding) ? binding : throw new FormatException($"Unknown key or button '{name}'.");

    public static bool TryParse(string? name, out GameBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string n = name.Trim();
        switch (n.ToUpperInvariant())
        {
            case "MOUSELEFT": binding = Mouse(GameMouseButton.Left); return true;
            case "MOUSERIGHT": binding = Mouse(GameMouseButton.Right); return true;
            case "MOUSEMIDDLE": binding = Mouse(GameMouseButton.Middle); return true;
        }

        if (Keys.TryGetValue(n.ToUpperInvariant(), out ushort scan))
        {
            binding = Key(scan);
            return true;
        }

        return false;
    }

    public override string ToString() =>
        IsMouse ? "Mouse" + Button
        : Names.TryGetValue(ScanCode, out var name) ? name
        : "0x" + ScanCode.ToString("X2", CultureInfo.InvariantCulture);

    // PC/AT scan code set 1, the codes DirectInput reports; (display name, scan code).
    private static List<(string Name, ushort Scan)> KeyTable()
    {
        var table = new List<(string, ushort)>
        {
            ("Esc", 0x01), ("Tab", 0x0F), ("Enter", 0x1C), ("LeftCtrl", 0x1D), ("LeftShift", 0x2A),
            ("LeftAlt", 0x38), ("Space", 0x39), ("CapsLock", 0x3A), ("0", 0x0B),
        };
        AddRow(table, "QWERTYUIOP", 0x10);
        AddRow(table, "ASDFGHJKL", 0x1E);
        AddRow(table, "ZXCVBNM", 0x2C);
        AddRow(table, "123456789", 0x02);
        for (int f = 1; f <= 10; f++)
        {
            table.Add(("F" + f.ToString(CultureInfo.InvariantCulture), (ushort)(0x3A + f)));
        }

        return table;

        static void AddRow(List<(string, ushort)> table, string row, ushort first)
        {
            for (int i = 0; i < row.Length; i++)
            {
                table.Add((row[i].ToString(), (ushort)(first + i)));
            }
        }
    }
}

/// <summary>
/// Key bindings for one game (ADR-0017), stored as JSON with names (<see cref="GameBinding"/>).
/// <see cref="Executables"/> lists the game's program files: input is only sent while one of them has focus,
/// and G7 starts head look when one starts.
/// </summary>
public sealed record GameProfile
{
    public string Name { get; init; } = "Game";

    /// <summary>Program file names, e.g. <c>SkyrimSE.exe</c>. Empty = send to whatever has focus.</summary>
    public IReadOnlyList<string> Executables { get; init; } = [];

    /// <summary>Command → key or button name. A missing command is not sent.</summary>
    public IReadOnlyDictionary<GameCommand, string> Bindings { get; init; } = new Dictionary<GameCommand, string>();

    /// <summary>Keys cycled by point-flick up / down (favourites). Empty = off.</summary>
    public IReadOnlyList<string> Favourites { get; init; } = [];

    /// <summary>
    /// Skyrim (Special / Anniversary / Legendary Edition) default PC keys. Skyrim runs by default, so moving is
    /// run and <see cref="GameCommand.Sprint"/> sprints. Mouse buttons are per hand: left button = left hand.
    /// </summary>
    public static GameProfile Skyrim { get; } = new()
    {
        Name = "Skyrim",
        Executables = ["SkyrimSE.exe", "TESV.exe"],
        Bindings = new Dictionary<GameCommand, string>
        {
            [GameCommand.MoveForward] = "W",
            [GameCommand.MoveBack] = "S",
            [GameCommand.StrafeLeft] = "A",
            [GameCommand.StrafeRight] = "D",
            [GameCommand.Sprint] = "LeftAlt",
            [GameCommand.Jump] = "Space",
            [GameCommand.Sneak] = "LeftCtrl",
            [GameCommand.Activate] = "E",
            [GameCommand.DrawWeapon] = "R",
            [GameCommand.Shout] = "Z",
            [GameCommand.Map] = "M",
            [GameCommand.Menu] = "Tab",
            [GameCommand.LeftHand] = "MouseLeft",
            [GameCommand.RightHand] = "MouseRight",
        },
        Favourites = ["1", "2", "3", "4", "5", "6", "7", "8"],
    };

    /// <summary>The binding of <paramref name="command"/>, or none when unbound or the name is unknown.</summary>
    public GameBinding Resolve(GameCommand command) =>
        Bindings.TryGetValue(command, out var name) && GameBinding.TryParse(name, out var binding) ? binding : default;

    /// <summary>Names in <see cref="Bindings"/> and <see cref="Favourites"/> that are not keys or buttons.</summary>
    public IReadOnlyList<string> UnknownNames() =>
        [.. Bindings.Values.Concat(Favourites).Where(n => !GameBinding.TryParse(n, out _)).Distinct(StringComparer.Ordinal)];
}
