using System.Text.RegularExpressions;
using Grevstation.Installer;
using static Grevstation.Installer.PadAction;

// Installer controller support: the pure input logic, plus static checks that the WPF installer
// wires it up the way the logic assumes (logical focus, highlight on IsFocused, window activation).
var failures = 0;
void Check(bool ok, string what) { if (ok) Console.WriteLine($"  ok  {what}"); else { failures++; Console.WriteLine($"FAIL  {what}"); } }
static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

// 1. Presses are never dropped, even back to back.
{
    var pad = new PadInput();
    var a = pad.Update(PadInput.DPadDown, Ms(0));
    pad.Update(0, Ms(20));
    var b = pad.Update(PadInput.DPadDown, Ms(40));
    pad.Update(0, Ms(60));
    var c = pad.Update(PadInput.ButtonA, Ms(80));
    Check(a.SequenceEqual([Down]) && b.SequenceEqual([Down]) && c.SequenceEqual([Accept]), "two quick Down taps then A within 80 ms all register");
}
// 2. Two buttons pressed in the same poll both register.
{
    var pad = new PadInput();
    var both = pad.Update(PadInput.DPadRight | PadInput.ButtonA, Ms(0));
    Check(both.Contains(Right) && both.Contains(Accept), "simultaneous presses in one poll both register");
}
// 3. Holding a direction repeats after the delay, then at the interval; releasing stops it.
{
    var pad = new PadInput();
    var actions = new List<PadAction>();
    for (var t = 0; t <= 1000; t += 10) actions.AddRange(pad.Update(PadInput.DPadDown, Ms(t)));
    var expected = 1 + 1 + (int)((1000 - 380) / 110); // first press, first repeat at 380 ms, then every 110 ms
    Check(actions.All(x => x == Down) && actions.Count == expected, $"holding Down for 1 s gives {expected} moves (got {actions.Count})");
    var after = new List<PadAction>();
    for (var t = 1010; t <= 1500; t += 10) after.AddRange(pad.Update(0, Ms(t)));
    Check(after.Count == 0, "releasing stops the repeat");
}
// 4. Accept, Back and Start never repeat while held.
{
    var pad = new PadInput();
    var actions = new List<PadAction>();
    for (var t = 0; t <= 2000; t += 10) actions.AddRange(pad.Update(PadInput.ButtonA | PadInput.ButtonB | PadInput.Start, Ms(t)));
    Check(actions.Count(x => x == Accept) == 1 && actions.Count(x => x == Back) == 1 && actions.Count(x => x == Start) == 1, "A, B and Start fire once per press");
}
// 5. The left stick navigates like the D-pad, with a dead zone.
{
    Check(PadInput.Combine(0, 0, 30000) == PadInput.DPadUp, "stick up maps to Up");
    Check(PadInput.Combine(0, -30000, 0) == PadInput.DPadLeft, "stick left maps to Left");
    Check(PadInput.Combine(0, 9000, -9000) == 0, "small stick movement is ignored");
    var pad = new PadInput();
    Check(pad.Update(PadInput.Combine(0, 0, -32000), Ms(0)).SequenceEqual([Down]), "stick down navigates Down");
}
// 6. Switching direction while holding repeats the new direction only.
{
    var pad = new PadInput();
    pad.Update(PadInput.DPadDown, Ms(0));
    var switched = pad.Update(PadInput.DPadDown | PadInput.DPadRight, Ms(100));
    var later = new List<PadAction>();
    for (var t = 110; t <= 900; t += 10) later.AddRange(pad.Update(PadInput.DPadDown | PadInput.DPadRight, Ms(t)));
    Check(switched.SequenceEqual([Right]) && later.Count > 0 && later.All(x => x == Right), "the newest held direction is the one that repeats");
}
// 7. Reset forgets held buttons, so a press after Reset counts as new.
{
    var pad = new PadInput();
    pad.Update(PadInput.ButtonA, Ms(0));
    pad.Reset();
    Check(pad.Update(PadInput.ButtonA, Ms(10)).SequenceEqual([Accept]), "a button still held after Reset registers once");
}

// Static wiring checks on the installer itself.
var root = AppContext.BaseDirectory;
while (!Directory.Exists(Path.Combine(root, "installer")) && Directory.GetParent(root) is { } parent) root = parent.FullName;
var xaml = File.ReadAllText(Path.Combine(root, "installer", "Launcher", "MainWindow.xaml"));
var code = File.ReadAllText(Path.Combine(root, "installer", "Launcher", "MainWindow.xaml.cs"));
Check(!xaml.Contains("Property=\"IsKeyboardFocused\""), "focus highlights use IsFocused, so they show even when the window isn't active");
Check(Regex.Matches(xaml, "Property=\"IsFocused\"").Count >= 3, "every focusable style has an IsFocused highlight");
Check(Regex.IsMatch(code, @"new PadInput\(\)|PadInput\s+_\w+\s*=\s*new\(\)") && code.Contains("PadInput.Combine(") && code.Contains("_pad.Update("), "the installer uses PadInput for controller input");
Check(code.Contains("FocusManager.GetFocusedElement(this)"), "controller input follows logical focus, not keyboard focus");
Check(code.Contains("Activate()"), "the window brings itself forward on controller input");
Check(!code.Contains("_lastControllerAction"), "no time window that drops presses");
Check(code.Contains("PadAction.Start"), "Start continues to the next step");

Console.WriteLine(failures == 0 ? "Installer controller support passed." : $"{failures} installer controller check(s) failed.");
return failures == 0 ? 0 : 1;
