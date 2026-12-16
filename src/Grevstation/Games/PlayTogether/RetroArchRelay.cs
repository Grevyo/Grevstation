using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Grevstation.Games.PlayTogether;

/// <summary>How to join a friend's RetroArch game: one of RetroArch's own relays and a room code.</summary>
public sealed record RetroArchJoin(string Relay, string Session)
{
    /// <summary>Checked again here, whatever grev.dad sent: only known relays, only a well-formed code.</summary>
    public bool IsValid => RetroArchRelay.Find(Relay) is not null && Regex.IsMatch(Session ?? "", @"\A[A-Za-z0-9+/]{16}\z");
}

public sealed record RetroArchRelay(string Name, string Host, int Port = 55435)
{
    /// <summary>The public relays RetroArch itself offers, as its lobby server lists them.</summary>
    public static IReadOnlyList<RetroArchRelay> All { get; } =
    [
        new("madrid", "europe-west1.relay.retroarch.com"),
        new("nyc", "us-east1.relay.retroarch.com"),
        new("saopaulo", "southamerica-east1.relay.retroarch.com"),
        new("singapore", "asia-southeast1.relay.retroarch.com")
    ];

    public static RetroArchRelay? Find(string? name) => All.FirstOrDefault(relay => relay.Name == name);

    /// <summary>The relay that answers this console first, which is the one with the least delay.</summary>
    public static async Task<RetroArchRelay> FindNearestAsync(IReadOnlyList<RetroArchRelay>? relays = null, CancellationToken cancellationToken = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(8));
        var attempts = (relays ?? All).Select(async relay =>
        {
            using var client = new TcpClient();
            await client.ConnectAsync(relay.Host, relay.Port, stop.Token);
            return relay;
        }).ToList();
        while (attempts.Count > 0)
        {
            var finished = await Task.WhenAny(attempts);
            attempts.Remove(finished);
            if (finished.IsCompletedSuccessfully)
            {
                stop.Cancel();
                foreach (var other in attempts) _ = other.ContinueWith(task => task.Exception, TaskScheduler.Default);
                return await finished;
            }
            _ = finished.Exception;
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("RetroArch's online relays could not be reached. Check the internet connection and try again.");
    }
}

/// <summary>
/// Sits between this console's RetroArch and the relay. RetroArch only ever shares a new room's code
/// by publishing the room, with the player's address, on its public list. Passing the connection
/// through here lets Grevstation read the code itself and hand it to one friend, so rooms stay private.
/// Everything else is passed on untouched.
/// </summary>
public sealed class RetroArchRelayBridge : IDisposable
{
    // The relay's answer to "new room": "RATS" followed by 12 bytes that identify the room.
    private static ReadOnlySpan<byte> SessionMagic => "RATS"u8;
    private const int SessionReplyBytes = 16;

    private readonly RetroArchRelay _relay;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<string> _session = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RetroArchRelayBridge(RetroArchRelay relay)
    {
        _relay = relay;
        _listener.Start();
        LocalPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int LocalPort { get; }

    /// <summary>The room code, once RetroArch has opened its room.</summary>
    public Task<string> Session => _session.Task;

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
                _ = PassThroughAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task PassThroughAsync(TcpClient local)
    {
        using var ownedLocal = local;
        using var remote = new TcpClient();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            // Every few milliseconds count in a game: never hold small packets back.
            local.NoDelay = true;
            remote.NoDelay = true;
            await remote.ConnectAsync(_relay.Host, _relay.Port, stop.Token);
            var up = CopyAsync(local.GetStream(), remote.GetStream(), sniff: false, stop.Token);
            var down = CopyAsync(remote.GetStream(), local.GetStream(), sniff: !_session.Task.IsCompleted, stop.Token);
            await Task.WhenAny(up, down);
            stop.Cancel();
            await Task.WhenAll(up, down);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task CopyAsync(NetworkStream from, NetworkStream to, bool sniff, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var reply = new List<byte>(SessionReplyBytes);
        int read;
        while ((read = await from.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (sniff)
            {
                reply.AddRange(buffer.Take(Math.Min(read, SessionReplyBytes - reply.Count)));
                if (reply.Count == SessionReplyBytes)
                {
                    sniff = false;
                    if (reply.Take(4).SequenceEqual(SessionMagic.ToArray()) && reply.Skip(4).Any(value => value != 0))
                        _session.TrySetResult(Convert.ToBase64String(reply.Skip(4).ToArray()));
                }
            }
            await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        _session.TrySetCanceled();
    }
}
