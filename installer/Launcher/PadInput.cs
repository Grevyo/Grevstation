namespace Grevstation.Installer;

/// <summary>What a controller press asks the installer to do.</summary>
public enum PadAction { Up, Down, Left, Right, Accept, Back, Start }

/// <summary>
/// Turns raw XInput button states into installer actions. It has no UI dependencies so it can be
/// tested on its own (tests/InstallerController).
///
/// Every new press produces an action — nothing is dropped, even when two presses arrive within one
/// poll of each other. A held direction repeats after a short delay, like a keyboard, so long lists
/// (the folder browser) can be scrolled by holding the D-pad or stick. Accept, Back and Start only
/// fire once per press.
/// </summary>
public sealed class PadInput
{
    public const ushort DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008;
    public const ushort Start = 0x0010, ButtonA = 0x1000, ButtonB = 0x2000;
    /// <summary>Stick deflection that counts as a direction (about half way).</summary>
    public const short StickThreshold = 16000;

    public static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(380);
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(110);

    private static readonly (ushort Mask, PadAction Action)[] Directions =
        [(DPadUp, PadAction.Up), (DPadDown, PadAction.Down), (DPadLeft, PadAction.Left), (DPadRight, PadAction.Right)];
    private static readonly (ushort Mask, PadAction Action)[] Buttons =
        [(ButtonA, PadAction.Accept), (ButtonB, PadAction.Back), (Start, PadAction.Start)];

    private ushort _previous;
    private ushort _heldDirection;
    private TimeSpan _nextRepeat;

    /// <summary>Folds the left stick into the D-pad bits, so the stick navigates like the D-pad.</summary>
    public static ushort Combine(ushort buttons, short thumbX, short thumbY)
    {
        if (thumbY > StickThreshold) buttons |= DPadUp;
        else if (thumbY < -StickThreshold) buttons |= DPadDown;
        if (thumbX < -StickThreshold) buttons |= DPadLeft;
        else if (thumbX > StickThreshold) buttons |= DPadRight;
        return buttons;
    }

    /// <summary>Feed the combined button state from every connected pad, with a monotonic time.</summary>
    public List<PadAction> Update(ushort buttons, TimeSpan now)
    {
        var actions = new List<PadAction>();
        var pressed = (ushort)(buttons & ~_previous);
        _previous = buttons;

        foreach (var (mask, action) in Directions)
        {
            if ((pressed & mask) == 0) continue;
            actions.Add(action);
            // The newest direction becomes the one that repeats while held.
            _heldDirection = mask;
            _nextRepeat = now + RepeatDelay;
        }

        if (_heldDirection != 0)
        {
            if ((buttons & _heldDirection) == 0) _heldDirection = 0;
            else if ((pressed & _heldDirection) == 0 && now >= _nextRepeat)
            {
                actions.Add(Directions.First(d => d.Mask == _heldDirection).Action);
                _nextRepeat = now + RepeatInterval;
            }
        }

        foreach (var (mask, action) in Buttons)
        {
            if ((pressed & mask) != 0) actions.Add(action);
        }
        return actions;
    }

    /// <summary>Forget held buttons (e.g. after the window loses the controller to another app).</summary>
    public void Reset()
    {
        _previous = 0;
        _heldDirection = 0;
    }
}
