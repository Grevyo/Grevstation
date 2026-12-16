using System.Net.Http;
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

// The grev.dad feed, with GitHub as the backup. The network is faked.
const string releaseBase = "https://github.com/Grevyo/Grevstation/releases/download/";
var sha = new string('a', 64);
string Feed(string version = "99.1.0", string? url = null, string? hash = null) =>
    $$$"""{"ok":true,"version":"{{{version}}}","published":"2026-12-16T12:00:00Z","notes":"* Faster start","installer":{"url":"{{{url ?? $"{releaseBase}v{version}/GrevstationSetup.exe"}}}","sha256":"{{{hash ?? sha}}}","size":1}}""";
string GitHub(string version) =>
    $$$"""{"draft":false,"prerelease":false,"tag_name":"v{{{version}}}","published_at":"2026-12-16T12:00:00Z","body":"* From GitHub","assets":[{"name":"GrevstationSetup.exe","browser_download_url":"{{{releaseBase}}}v{{{version}}}/GrevstationSetup.exe"},{"name":"GrevstationSetup.sha256.txt","browser_download_url":"{{{releaseBase}}}v{{{version}}}/GrevstationSetup.sha256.txt"}]}""";
async Task<(GrevstationUpdate? Update, string? Source, List<string> Hosts)> Ask(Func<HttpResponseMessage> grevDad, string gitHubVersion = "99.2.0")
{
    var hosts = new List<string>();
    var service = new GrevstationUpdateService(new Grevstation.Storage.AppPaths(), new FakeNetwork(request =>
    {
        hosts.Add(request.RequestUri!.Host);
        return request.RequestUri.Host == "grev.dad" ? grevDad() : new HttpResponseMessage { Content = new StringContent(GitHub(gitHubVersion)) };
    }));
    return (await service.CheckAsync(), service.LastSource, hosts);
}
HttpResponseMessage Body(string text) => new() { Content = new StringContent(text) };

var fromGrevDad = await Ask(() => Body(Feed()));
Check(fromGrevDad is { Update: { Version: "99.1.0", Notes: "• Faster start" }, Source: "grev.dad" } && fromGrevDad.Update.Sha256 == sha, "grev.dad announces the update");
Check(fromGrevDad.Hosts.SequenceEqual(["grev.dad"]), "GitHub is not asked when grev.dad answers");
var current = GrevstationUpdateService.CurrentVersion.ToString(3);
var upToDate = await Ask(() => Body(Feed(current)));
Check(upToDate is { Update: null, Source: "grev.dad" } && upToDate.Hosts.Count == 1, "Same version on grev.dad: up to date");

foreach (var (name, answer) in new (string, Func<HttpResponseMessage>)[]
{
    ("grev.dad is down", () => throw new HttpRequestException("offline")),
    ("grev.dad is too slow", () => throw new TaskCanceledException()),
    ("the feed isn't deployed", () => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)),
    ("grev.dad answers with a web page", () => Body("<html></html>")),
    ("grev.dad answers null", () => Body("null")),
    ("grev.dad reports a problem", () => Body("""{"ok":false,"message":"x"}""")),
    ("the installer is on another site", () => Body(Feed(url: "https://example.com/GrevstationSetup.exe"))),
    ("the installer is from another repository", () => Body(Feed(url: "https://github.com/Grevyo/Other/releases/download/v99.1.0/GrevstationSetup.exe"))),
    ("the installer is an older version", () => Body(Feed(url: releaseBase + "v0.20.0/GrevstationSetup.exe"))),
    ("the checksum is missing", () => Body(Feed(hash: ""))),
})
{
    var fallback = await Ask(answer);
    Check(fallback is { Update.Version: "99.2.0", Source: "GitHub" }, "GitHub is used when " + name);
}

if (failures > 0) { Console.Error.WriteLine($"{failures} update check(s) failed."); return 1; }
Console.WriteLine("Update tests passed: night window, idle and running-app guards, jitter, missed-night start, daily prompt, failure back-off, just-updated notice, release notes, and grev.dad with GitHub as the backup.");
return 0;

sealed class FakeNetwork(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(answer(request));
}
