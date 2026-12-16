using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Grevstation.Games;
using Grevstation.Games.PlayTogether;
using Grevstation.Online;
using Grevstation.Storage;

var failures = 0;
void Check(bool condition, string name)
{
    if (condition) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + name);
}
bool Throws<T>(Action action) where T : Exception
{
    try { action(); return false; } catch (T) { return true; }
}

var root = Path.Combine(Path.GetTempPath(), "Grevstation-PlayTogether-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    // --- Which games ---------------------------------------------------------------------------
    Check(PlayTogetherRules.IsSupported(GamePlatform.SuperNintendo) && PlayTogetherRules.IsSupported(GamePlatform.Arcade), "Retro systems are supported");
    foreach (var platform in new[] { GamePlatform.PlayStation, GamePlatform.Nintendo64, GamePlatform.SegaDreamcast, GamePlatform.PlayStation2, GamePlatform.GameBoy })
        Check(!PlayTogetherRules.IsSupported(platform), $"{platform} is not offered");
    foreach (var platform in Enum.GetValues<GamePlatform>().Where(PlayTogetherRules.IsSupported))
    {
        Check(GameLaunchResolver.GetHostAppId(platform) == "retroarch", $"{platform} runs in RetroArch");
        Check(GameLaunchResolver.GetPreferredRetroArchCores(platform).Contains(PlayTogetherRules.CoreFor(platform)), $"{platform} uses a core the library knows");
    }

    // --- Every screen has something to select ----------------------------------------------------
    // App.xaml hides buttons labelled "Back", which would leave a controller with nothing to land on.
    var source = AppContext.BaseDirectory;
    while (source is not null && !File.Exists(Path.Combine(source, "src", "Grevstation", "MainWindow.PlayTogether.cs"))) source = Path.GetDirectoryName(source);
    Check(source is not null && !File.ReadAllText(Path.Combine(source, "src", "Grevstation", "MainWindow.PlayTogether.cs")).Contains("\"Back\"") &&
          !File.ReadAllText(Path.Combine(source, "src", "Grevstation", "Views", "PlayTogetherView.cs")).Contains("AddButton(\"Back\""), "No screen relies on a hidden Back button");

    // --- Same game? ----------------------------------------------------------------------------
    string Zip(string name, params (string Name, string Text)[] files)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in files)
            using (var writer = new StreamWriter(archive.CreateEntry(file.Name).Open())) writer.Write(file.Text);
        return path;
    }
    var rom = Path.Combine(root, "Game (USA).sfc");
    File.WriteAllText(rom, "game data");
    var key = GameFingerprint.Compute(rom, GamePlatform.SuperNintendo);
    Check(key.Length == 64 && key == key.ToLowerInvariant(), "Fingerprint is a lower-case SHA-256, as grev.dad requires");
    Check(GameFingerprint.Compute(Zip("renamed.zip", ("other name.sfc", "game data")), GamePlatform.SuperNintendo) == key, "A zipped copy with another name matches");
    Check(GameFingerprint.Compute(Zip("different.zip", ("Game (USA).sfc", "game dat4")), GamePlatform.SuperNintendo) != key, "A different version does not match");
    var arcade = GameFingerprint.Compute(Zip("a/set.zip", ("one.rom", "1"), ("two.rom", "2")), GamePlatform.Arcade);
    Check(GameFingerprint.Compute(Zip("b/set.zip", ("TWO.ROM", "2"), ("one.rom", "1")), GamePlatform.Arcade) == arcade, "An arcade set zipped in another order matches");
    Check(GameFingerprint.Compute(Zip("b/clone.zip", ("one.rom", "1"), ("two.rom", "2")), GamePlatform.Arcade) != arcade, "An arcade set with another name does not match");
    File.WriteAllText(rom, "changed data");
    Check(GameFingerprint.Compute(rom, GamePlatform.SuperNintendo) != key, "A changed file is read again");

    // --- Same core? ----------------------------------------------------------------------------
    var coreBytes = Encoding.ASCII.GetBytes("MZ new core");
    var oldBytes = Encoding.ASCII.GetBytes("MZ old core");
    var retroArch = Path.Combine(root, "RetroArch");
    var installed = Path.Combine(retroArch, "cores", "snes9x_libretro.dll");
    Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
    var sample = Path.Combine(root, "crc.txt");
    File.WriteAllText(sample, "123456789");
    Check(RetroArchCoreService.ComputeCrc32(sample) == 0xCBF43926, "CRC-32 standard check value");
    File.WriteAllBytes(sample, coreBytes);
    var newest = RetroArchCoreService.ComputeCrc32(sample);
    byte[] zipped;
    using (var memory = new MemoryStream())
    {
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("snes9x_libretro.dll").Open()) entry.Write(coreBytes);
        zipped = memory.ToArray();
    }
    var downloads = 0;
    var online = true;
    var cores = new RetroArchCoreService(new HttpClient(new FakeNetwork(request =>
    {
        if (!online) throw new HttpRequestException("offline");
        if (request.RequestUri!.AbsolutePath.EndsWith(".index-extended"))
            return new(HttpStatusCode.OK) { Content = new StringContent($"2026-12-16 11111111 snes9x2010_libretro.dll.zip\n2026-12-16 {newest:x8} snes9x_libretro.dll.zip\n") };
        downloads++;
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zipped) };
    })));
    File.WriteAllBytes(installed, oldBytes);
    await cores.EnsureOnlineCoreAsync(retroArch, "snes9x");
    Check(downloads == 1 && File.ReadAllBytes(installed).SequenceEqual(coreBytes), "An older core moves to the newest build");
    await cores.EnsureOnlineCoreAsync(retroArch, "snes9x");
    Check(downloads == 1, "The newest core isn't downloaded again");
    online = false;
    Check(await cores.EnsureOnlineCoreAsync(retroArch, "snes9x") == installed, "Offline from libretro, the installed core is used");
    var missing = false;
    try { await cores.EnsureOnlineCoreAsync(retroArch, "mesen"); } catch (InvalidOperationException) { missing = true; }
    Check(missing, "No core and no internet says so");

    // --- Settings and command line -------------------------------------------------------------
    var folder = Path.Combine(root, "Online");
    var host = RetroArchNetplay.PrepareHost(folder, installed, "Grev \"%PATH%\" & co", 50123);
    var hostSettings = File.ReadAllLines(host.SettingsFile);
    foreach (var line in new[]
             {
                 "netplay_public_announce = \"false\"", "netplay_nat_traversal = \"false\"", "netplay_use_mitm_server = \"true\"",
                 "netplay_mitm_server = \"custom\"", "netplay_custom_mitm_server = \"127.0.0.1|50123\"", "config_save_on_exit = \"false\"",
                 "savestate_auto_load = \"false\"", "savestate_auto_save = \"false\"", "netplay_password = \"\""
             })
        Check(hostSettings.Contains(line), "Host setting: " + line);
    Check(!hostSettings.Any(line => line.StartsWith("savefile_directory")), "The host plays on their own save");
    Check(host.Arguments == $"--appendconfig \"{host.SettingsFile}\" --host --nick \"Grev PATH  co\"", "Host command line, with a safe name");
    Check(RetroArchNetplay.SafeName("日本") == "Player" && RetroArchNetplay.SafeName(new string('a', 60)).Length == 31, "Names RetroArch can't show");

    var join = new RetroArchJoin("madrid", "AAECAwQFBgcICQoL");
    var guest = RetroArchNetplay.PrepareGuest(folder, installed, "Friend", join);
    Check(guest.Arguments.Contains("--connect \"europe-west1.relay.retroarch.com|55435|AAECAwQFBgcICQoL\""), "Guest joins the relay room");
    Check(File.ReadAllText(guest.SettingsFile).Contains("savefile_directory = \"" + Path.Combine(folder, "GuestSaves")), "A guest's own saves are never touched");
    Check(!File.ReadAllText(guest.SettingsFile).Contains("mitm"), "Nothing is left over from hosting");
    foreach (var bad in new[]
             {
                 join with { Relay = "evil.example" }, join with { Session = "short" }, join with { Session = "AAECAwQFBgcICQoL\" --x" },
                 join with { Session = "AAECAwQFBgcICQoL\n" }, join with { Session = null! }, join with { Relay = null! }
             })
        Check(!bad.IsValid && Throws<InvalidOperationException>(() => RetroArchNetplay.PrepareGuest(folder, installed, "Friend", bad)), $"Refuses {bad}");
    Check(GameLaunchResolver.RetroArchArguments(null, "core.dll", "game.sfc", null) == "-L \"core.dll\" -f \"game.sfc\"", "An ordinary launch has no online settings");
    Check(GameLaunchResolver.RetroArchArguments("my.cfg", "core.dll", "game.sfc", host) == $"-c \"my.cfg\" -L \"core.dll\" {host.Arguments} -f \"game.sfc\"", "Online launch command line");

    // --- What grev.dad sends -------------------------------------------------------------------
    var invites = JsonSerializer.Deserialize<PlayInvitesApiResponse>("""
        {"ok":true,"invites":[{"id":"a0000000-0000-4000-8000-000000000001","role":"guest","friendUserId":"u","friendName":"Ann","system":"retroarch",
        "platform":"SuperNintendo","gameTitle":"My Game","gameKey":"k","core":"snes9x","coreKey":"c","emulatorVersion":"1.22.2","status":"ready",
        "join":{"relay":"madrid","session":"AAECAwQFBgcICQoL"},"createdAt":1,"expiresAt":2},
        {"id":"b","role":"host","friendUserId":"u","friendName":"Bob","system":"retroarch","platform":"Arcade","gameTitle":"G","gameKey":"k",
        "core":"fbneo","coreKey":"c","emulatorVersion":"1.22.2","status":"pending","join":null,"createdAt":1,"expiresAt":2}]}
        """, JsonDefaults.IndentedWeb)!.Invites!;
    Check(invites is [{ IsHost: false, Join.IsValid: true, FriendName: "Ann" }, { IsHost: true, Join: null }], "Invites are read as grev.dad sends them");

    // --- The bridge, against a stand-in relay --------------------------------------------------
    byte[] room = [.. "RATS"u8, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
    using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
    {
        var relayListener = new TcpListener(IPAddress.Loopback, 0);
        relayListener.Start();
        var relay = new RetroArchRelay("test", "127.0.0.1", ((IPEndPoint)relayListener.LocalEndpoint).Port);
        Check(await RetroArchRelay.FindNearestAsync([new("closed", "127.0.0.1", 1), relay]) == relay, "Picks a relay that answers");
        (await relayListener.AcceptTcpClientAsync(stop.Token)).Dispose();

        using var bridge = new RetroArchRelayBridge(relay);
        using var retro = new TcpClient();
        await retro.ConnectAsync(IPAddress.Loopback, bridge.LocalPort, stop.Token);
        using var far = await relayListener.AcceptTcpClientAsync(stop.Token);
        var request = new byte[16];
        "RATS"u8.CopyTo(request);
        await retro.GetStream().WriteAsync(request, stop.Token);
        Check((await Read(far, 16, stop.Token)).SequenceEqual(request), "RetroArch's request reaches the relay unchanged");
        // The answer arriving in two pieces must still be understood.
        await far.GetStream().WriteAsync(room.AsMemory(0, 5), stop.Token);
        await Task.Delay(50, stop.Token);
        Check(!bridge.Session.IsCompleted, "Half an answer is not a room code");
        await far.GetStream().WriteAsync(room.AsMemory(5), stop.Token);
        Check((await Read(retro, 16, stop.Token)).SequenceEqual(room), "The relay's answer reaches RetroArch unchanged");
        var code = await bridge.Session.WaitAsync(stop.Token);
        Check(code == Convert.ToBase64String(room.AsSpan(4)) && new RetroArchJoin("nyc", code).IsValid, "The room code is read");

        // RetroArch opens one more connection per friend who joins.
        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, bridge.LocalPort, stop.Token);
        using var secondFar = await relayListener.AcceptTcpClientAsync(stop.Token);
        var data = new byte[200_000];
        Random.Shared.NextBytes(data);
        var sending = second.GetStream().WriteAsync(data, stop.Token).AsTask();
        Check((await Read(secondFar, data.Length, stop.Token)).SequenceEqual(data), "Game data is passed on whole");
        await sending;
        secondFar.Close();
        Check(await second.GetStream().ReadAsync(new byte[1], stop.Token) == 0, "A friend leaving closes their connection");
        bridge.Dispose();
        Check(await Ended(retro, stop.Token), "Closing the bridge closes the game's connection");
        relayListener.Stop();
    }

    // --- Optional: RetroArch's real relays (dotnet run -- --live) --------------------------------
    if (args.Contains("--live"))
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var relay = await RetroArchRelay.FindNearestAsync(cancellationToken: stop.Token);
        using var bridge = new RetroArchRelayBridge(relay);
        using var hostSide = new TcpClient();
        await hostSide.ConnectAsync(IPAddress.Loopback, bridge.LocalPort, stop.Token);
        var request = new byte[16];
        "RATS"u8.CopyTo(request);
        await hostSide.GetStream().WriteAsync(request, stop.Token);
        await Read(hostSide, 16, stop.Token);
        var code = await bridge.Session.WaitAsync(stop.Token);
        Check(new RetroArchJoin(relay.Name, code).IsValid, "Live relay opens a room");

        // The guest goes straight to the relay with the room code, as RetroArch --connect does.
        using var guestSide = new TcpClient();
        await guestSide.ConnectAsync(relay.Host, relay.Port, stop.Token);
        await guestSide.GetStream().WriteAsync((byte[])[.. "RATS"u8, .. Convert.FromBase64String(code)], stop.Token);
        // The relay tells the host someone is here ("RATL"); the host answers on a new connection.
        byte[] link;
        do
        {
            link = await Read(hostSide, 4, stop.Token);
            if (link.AsSpan().SequenceEqual("RATP"u8)) await hostSide.GetStream().WriteAsync(link, stop.Token);
        } while (link.AsSpan().SequenceEqual("RATP"u8));
        Check(link.AsSpan().SequenceEqual("RATL"u8), "Live relay announces the guest");
        var guestId = await Read(hostSide, 12, stop.Token);
        using var linkSide = new TcpClient();
        await linkSide.ConnectAsync(IPAddress.Loopback, bridge.LocalPort, stop.Token);
        await linkSide.GetStream().WriteAsync((byte[])[.. "RATL"u8, .. guestId], stop.Token);
        await linkSide.GetStream().WriteAsync("hello guest"u8.ToArray(), stop.Token);
        Check(Encoding.ASCII.GetString(await Read(guestSide, 11, stop.Token)) == "hello guest", "Live: host to guest");
        await guestSide.GetStream().WriteAsync("hello host"u8.ToArray(), stop.Token);
        Check(Encoding.ASCII.GetString(await Read(linkSide, 10, stop.Token)) == "hello host", "Live: guest to host");
        Console.WriteLine($"Live relay: {relay.Name}");
    }
}
finally { Directory.Delete(root, recursive: true); }

if (failures > 0) { Console.Error.WriteLine($"{failures} Play together check(s) failed."); return 1; }
Console.WriteLine("PASS: Play together");
return 0;

static async Task<byte[]> Read(TcpClient client, int count, CancellationToken token)
{
    var buffer = new byte[count];
    await client.GetStream().ReadExactlyAsync(buffer, token);
    return buffer;
}

static async Task<bool> Ended(TcpClient client, CancellationToken token)
{
    try { return await client.GetStream().ReadAsync(new byte[1], token) == 0; }
    catch (IOException) { return true; }
}

sealed class FakeNetwork(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(answer(request));
}
