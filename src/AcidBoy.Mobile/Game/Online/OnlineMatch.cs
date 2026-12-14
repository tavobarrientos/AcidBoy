using System.Collections.Concurrent;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.Online;
using AcidBoy.Online.Games;

namespace AcidBoy.Mobile.Game.Online;

/// <summary>
/// An AcidBoy Online match in progress: the game's result tracker, if it has one, reads its memory after every linked
/// frame (on the emulation thread), and the play page sends what it saw to the server (on the main thread). Both
/// players report the same results; the server counts those that agree.
/// </summary>
internal sealed class OnlineMatch(MatchReadyDto ready, IGameResultTracker? tracker)
{
    private readonly ConcurrentQueue<(ResultKind Kind, string Payload)> _results = new();
    private int _sequence;

    public MatchReadyDto Ready => ready;

    /// <summary>On the emulation thread, after each frame run in lockstep with the other player. Trackers read Game Boy games only.</summary>
    public void FrameDone(IEmulator emulator)
    {
        if (tracker is null || emulator is not GameBoy gb) return;
        tracker.Update(gb);
        while (tracker.TryTake(out var kind, out string payload)) _results.Enqueue((kind, payload));
    }

    /// <summary>On the main thread: sends the results seen since the last call, and describes each for the player.</summary>
    public void Report(OnlineClient client, Action<string> announce)
    {
        while (_results.TryDequeue(out var result))
        {
            client.ReportResult(ready.MatchId, new ReportResultRequest(_sequence++, result.Kind, result.Payload));
            announce(result.Kind == ResultKind.Set && MatchResults.SetAnnouncement(result.Payload, ready.IsHost) is { } set
                ? set
                : MatchResults.Describe(result.Kind, result.Payload, ready.IsHost));
        }
    }
}
