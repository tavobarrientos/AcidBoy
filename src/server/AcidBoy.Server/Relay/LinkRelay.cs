using System.Collections.Concurrent;
using System.Net.WebSockets;
using AcidBoy.Online;
using AcidBoy.Server.Data;
using AcidBoy.Server.Matches;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server.Relay;

public sealed class RelayOptions
{
    public const string Section = "Relay";

    /// <summary>How long the first player waits for the second to reach the relay.</summary>
    public TimeSpan WaitForPartner { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A match ends when neither side sends anything for this long. Emulators send sync messages
    /// constantly while running, but go quiet while a player is paused in a menu.
    /// </summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Pairs the two WebSockets of a match at <c>/relay/{matchId}</c> and copies messages between them
/// unchanged. The relay never interprets the link protocol except to notice the 1-byte goodbye
/// (<c>Bye</c> = 5) that tells a clean exit from a dropped connection.
/// </summary>
public sealed class LinkRelay(IServiceScopeFactory scopes, RelayTickets tickets, IOptions<RelayOptions> options,
    TimeProvider time, ILogger<LinkRelay> log, IHostApplicationLifetime lifetime, Lobby.LobbyState lobby)
{
    private const byte ByeMessage = 5;

    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();
    private readonly ConcurrentDictionary<Guid, bool> _reached = new();
    private readonly RelayOptions _options = options.Value;

    private sealed class Session(Guid matchId, Guid firstAccount)
    {
        public Guid MatchId { get; } = matchId;
        public Guid FirstAccount { get; } = firstAccount;
        public TaskCompletionSource<WebSocket> Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid SecondAccount { get; set; }
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Matches currently being relayed or waiting for their second player.</summary>
    public int ActiveSessions => _sessions.Count;

    /// <summary>
    /// Called when a match is created. If neither player reaches the relay in time (their emulator
    /// failed to connect), the match is ended here, since no relay session exists to end it.
    /// </summary>
    public void Expect(Guid matchId) => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(_options.WaitForPartner * 2, time, lifetime.ApplicationStopping);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_reached.TryRemove(matchId, out _)) return; // a relay session took care of it
        try
        {
            await WithMatches(m => m.EndAsync(matchId, MatchEndReason.NeverConnected, 0));
            await lobby.MatchEndedAsync(matchId);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Could not end match {Match}", matchId);
        }
    });

    public async Task HandleAsync(HttpContext context, Guid matchId)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var account = tickets.Redeem(context.Request.Query["ticket"], matchId);
        if (account is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        using (var scope = scopes.CreateScope())
        {
            var match = await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Matches.FindAsync([matchId], context.RequestAborted);
            if (match is null || match.EndedAt is not null || (match.HostId != account && match.GuestId != account))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        _reached[matchId] = true;
        var fresh = new Session(matchId, account.Value);
        var session = _sessions.GetOrAdd(matchId, fresh);
        if (session == fresh)
        {
            await RunAsync(session, socket);
            return;
        }
        if (session.FirstAccount != account) session.SecondAccount = account.Value;
        if (session.FirstAccount == account || !session.Second.TrySetResult(socket))
        {
            await CloseQuietly(socket, WebSocketCloseStatus.PolicyViolation, "Already connected");
            return;
        }
        await session.Done.Task; // the first player's request relays for both; keep this socket open until it is done
    }

    private async Task RunAsync(Session session, WebSocket first)
    {
        var stopping = lifetime.ApplicationStopping;
        MatchEndReason reason = MatchEndReason.Error;
        long bytes = 0;
        Guid? endedBy = null;
        try
        {
            WebSocket second;
            try
            {
                second = await session.Second.Task.WaitAsync(_options.WaitForPartner, time, stopping);
            }
            catch (TimeoutException)
            {
                reason = MatchEndReason.NeverConnected;
                await CloseQuietly(first, WebSocketCloseStatus.NormalClosure, "The other player did not connect");
                return;
            }

            await WithMatches(m => m.MarkConnectedAsync(session.MatchId));
            (reason, bytes, bool firstEnded) = await PumpAsync(first, second, stopping);
            endedBy = firstEnded ? session.FirstAccount : session.SecondAccount;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            reason = MatchEndReason.Error; // the server is stopping
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Relay for match {Match} failed", session.MatchId);
            reason = MatchEndReason.Error;
        }
        finally
        {
            _sessions.TryRemove(session.MatchId, out _);
            session.Done.TrySetResult();
            try
            {
                await WithMatches(m => m.EndAsync(session.MatchId, reason, bytes));
                await lobby.MatchEndedAsync(session.MatchId);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Could not record the end of match {Match}", session.MatchId);
            }
            log.LogInformation("Match {Match} ended: {Reason} by {Account} ({How}), {Bytes} bytes relayed",
                session.MatchId, reason, endedBy?.ToString() ?? "-", reason switch
                {
                    MatchEndReason.Clean => "unplugged",
                    MatchEndReason.Disconnect => "connection dropped",
                    MatchEndReason.Timeout => "no traffic",
                    _ => "n/a",
                }, bytes);
        }
    }

    private sealed class Direction
    {
        public long Bytes;
        public bool SaidBye;
    }

    /// <summary>Relays until one side leaves; also returns whether that side was <paramref name="a"/>.</summary>
    private async Task<(MatchEndReason, long, bool)> PumpAsync(WebSocket a, WebSocket b, CancellationToken stopping)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        long lastActivity = time.GetTimestamp();
        bool idle = false;
        var fromA = new Direction();
        var fromB = new Direction();

        var watchdog = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(_options.IdleTimeout.TotalSeconds / 4, 0.05, 5)), time);
            while (await timer.WaitForNextTickAsync(cancel.Token))
            {
                if (time.GetElapsedTime(Interlocked.Read(ref lastActivity)) < _options.IdleTimeout) continue;
                idle = true;
                await cancel.CancelAsync();
            }
        });

        var aToB = CopyAsync(a, b, fromA, () => Interlocked.Exchange(ref lastActivity, time.GetTimestamp()), cancel.Token);
        var bToA = CopyAsync(b, a, fromB, () => Interlocked.Exchange(ref lastActivity, time.GetTimestamp()), cancel.Token);
        var ended = await Task.WhenAny(aToB, bToA);
        bool clean = !ended.IsFaulted && !ended.IsCanceled && (ended == aToB ? fromA : fromB).SaidBye;

        // One side is gone: answer its close (completing the handshake), tell the other one, give it a
        // moment to close its end, then stop relaying.
        await CloseQuietly(ended == aToB ? a : b, WebSocketCloseStatus.NormalClosure, "Bye");
        await CloseQuietly(ended == aToB ? b : a, WebSocketCloseStatus.NormalClosure, clean ? "The other player left" : "The other player's connection was lost");
        var other = ended == aToB ? bToA : aToB;
        await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(2), time, CancellationToken.None));
        await cancel.CancelAsync();
        try
        {
            await Task.WhenAll(aToB, bToA, watchdog);
        }
        catch (Exception) { } // the copies end by cancellation or a dropped socket; the reason is decided above

        var reason = stopping.IsCancellationRequested ? MatchEndReason.Error
            : clean ? MatchEndReason.Clean
            : idle ? MatchEndReason.Timeout
            : MatchEndReason.Disconnect;
        return (reason, fromA.Bytes + fromB.Bytes, ended == aToB);
    }

    private static async Task CopyAsync(WebSocket from, WebSocket to, Direction stats, Action activity, CancellationToken ct)
    {
        var buffer = new byte[4096];
        bool messageStart = true;
        while (true)
        {
            var result = await from.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return;
            activity();
            stats.Bytes += result.Count;
            stats.SaidBye = messageStart && result.EndOfMessage && result.Count == 1 && buffer[0] == ByeMessage;
            messageStart = result.EndOfMessage;
            await to.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, ct);
        }
    }

    private static async Task CloseQuietly(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(status, description, timeout.Token);
            }
        }
        catch (Exception) { } // the socket is already gone
    }

    private async Task WithMatches(Func<MatchService, Task> action)
    {
        using var scope = scopes.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<MatchService>());
    }
}
