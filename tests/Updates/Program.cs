using Grevstation.Updates;

var failures = 0;
void Check(bool condition, string name)
{
    if (condition) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + name);
}

var now = new DateTimeOffset(2026, 12, 16, 3, 30, 0, TimeSpan.Zero);
var night = new DateTime(2026, 12, 16, 3, 30, 0);
var evening = new DateTime(2026, 12, 16, 20, 0, 0);
var on = new UpdatePreferences { InstallAutomatically = true };
var off = on with { InstallAutomatically = false };
var idle = TimeSpan.FromMinutes(30);

// Overnight install.
Check(UpdatePolicy.ShouldInstallOvernight(on, "0.21.0", night, TimeSpan.Zero, false, idle, now), "Installs at 03:30 when idle and nothing runs");
Check(!UpdatePolicy.ShouldInstallOvernight(off, "0.21.0", night, TimeSpan.Zero, false, idle, now), "Night installs switched off");
Check(!UpdatePolicy.ShouldInstallOvernight(on, null, night, TimeSpan.Zero, false, idle, now), "Nothing prepared");
Check(!UpdatePolicy.ShouldInstallOvernight(on, "0.21.0", night, TimeSpan.Zero, true, idle, now), "A game is running");
Check(!UpdatePolicy.ShouldInstallOvernight(on, "0.21.0", night, TimeSpan.Zero, false, TimeSpan.FromMinutes(2), now), "Someone is using it");
Check(!UpdatePolicy.ShouldInstallOvernight(on, "0.21.0", evening, TimeSpan.Zero, false, idle, now), "Not in the evening");
Check(!UpdatePolicy.ShouldInstallOvernight(on, "0.21.0", night, TimeSpan.FromMinutes(45), false, idle, now), "Jitter moves the window later");
var failedRecently = on with { LastAttemptVersion = "0.21.0", LastAttemptAt = now.AddHours(-1) };
Check(!UpdatePolicy.ShouldInstallOvernight(failedRecently, "0.21.0", night, TimeSpan.Zero, false, idle, now), "No loop after a failed attempt");
Check(UpdatePolicy.ShouldInstallOvernight(failedRecently, "0.22.0", night, TimeSpan.Zero, false, idle, now), "A newer version may try straight away");

// Jitter is stable and bounded.
Check(UpdatePolicy.Jitter("GREV-PC") == UpdatePolicy.Jitter("grev-pc"), "Jitter is stable and case-insensitive");
Check(UpdatePolicy.Jitter("GREV-PC") < TimeSpan.FromHours(1), "Jitter under an hour");

// Missed night → next start.
var readyLong = on with { PreparedVersion = "0.21.0", PreparedAt = now.AddHours(-26) };
var readyShort = on with { PreparedVersion = "0.21.0", PreparedAt = now.AddHours(-2) };
Check(UpdatePolicy.ShouldInstallAtStartup(readyLong, now), "Installs at start after a missed night");
Check(!UpdatePolicy.ShouldInstallAtStartup(readyShort, now), "Not straight after it was downloaded");
Check(!UpdatePolicy.ShouldInstallAtStartup(readyLong with { InstallAutomatically = false }, now), "Not when automatic installs are off");
Check(!UpdatePolicy.ShouldInstallAtStartup(readyLong with { LastAttemptVersion = "0.21.0", LastAttemptAt = now.AddMinutes(-10) }, now), "Not just after Not now");

// Daily prompt.
Check(UpdatePolicy.ShouldPrompt(on, true, evening), "Prompts when an update is ready");
Check(!UpdatePolicy.ShouldPrompt(on with { PromptDismissedOn = "2026-12-16" }, true, evening), "At most once a day");
Check(UpdatePolicy.ShouldPrompt(on with { PromptDismissedOn = "2026-12-15" }, true, evening), "Again the next day");
Check(!UpdatePolicy.ShouldPrompt(on, false, evening), "Nothing to say");

// Just-updated announcement.
Check(UpdatePolicy.JustUpdatedTo(on with { LastRunVersion = "0.20.0" }, new Version(0, 21, 0)) == "0.21.0", "Announces a new version once");
Check(UpdatePolicy.JustUpdatedTo(on with { LastRunVersion = "0.21.0" }, new Version(0, 21, 0)) is null, "Same version: nothing");
Check(UpdatePolicy.JustUpdatedTo(on, new Version(0, 21, 0)) is null, "First run: nothing");

// Release notes for a TV.
var notes = GrevstationUpdateService.CleanNotes("""
    ## What's Changed
    * **Silent installs** for Steam by @Grevyo in https://github.com/Grevyo/Grevstation/pull/4
    * Fix [the folder picker](https://example.com) colour

    **Full Changelog**: https://github.com/Grevyo/Grevstation/compare/v0.19.0...v0.20.0
    """);
Check(notes.Contains("• Silent installs for Steam") && !notes.Contains("@Grevyo") && !notes.Contains("https://"), "Notes are plain text: " + notes);
Check(notes.Contains("• Fix the folder picker colour"), "Links become text");
Check(!notes.Contains("Full Changelog"), "Changelog link dropped");
Check(GrevstationUpdateService.CleanNotes(null) == "", "No notes");
var bumpNotes = GrevstationUpdateService.CleanNotes("""
    ## What's Changed
    * Retro games pick up where you left off by @Grevyo in https://github.com/Grevyo/Grevstation/pull/11
    * Version 0.23.0 by @Grevyo in https://github.com/Grevyo/Grevstation/pull/13
    * Docs: automatic PCSX2 BIOS selection by @Grevyo in https://github.com/Grevyo/Grevstation/pull/14
    """);
Check(bumpNotes == "• Retro games pick up where you left off", "Version bumps, docs and the heading are left out: " + bumpNotes);

if (failures > 0) { Console.Error.WriteLine($"{failures} update check(s) failed."); return 1; }
Console.WriteLine("Update tests passed: night window, idle and running-app guards, jitter, missed-night start, daily prompt, failure back-off, just-updated notice and release notes.");
return 0;
