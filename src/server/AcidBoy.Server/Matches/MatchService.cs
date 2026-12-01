using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace AcidBoy.Server.Matches;

/// <summary>Creates, ends and lists matches (relayed link sessions).</summary>
public sealed class MatchService(AcidBoyDb db, TimeProvider time)
{
    public async Task<Match> CreateAsync(Guid hostId, GameInfo? hostGame, Guid guestId, GameInfo? guestGame, string? lobby, CancellationToken ct = default)
    {
        var match = new Match
        {
            HostId = hostId,
            GuestId = guestId,
            HostGameTitle = Truncate(hostGame?.Title, 64),
            HostRomSha1 = CleanSha1(hostGame?.Sha1),
            GuestGameTitle = Truncate(guestGame?.Title, 64),
            GuestRomSha1 = CleanSha1(guestGame?.Sha1),
            Lobby = lobby,
            StartedAt = time.GetUtcNow(),
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);
        return match;
    }

    public async Task MarkConnectedAsync(Guid matchId, CancellationToken ct = default) =>
        await db.Matches.Where(m => m.Id == matchId && m.ConnectedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ConnectedAt, time.GetUtcNow()), ct);

    /// <summary>Records how a match ended. Only the first call for a match has an effect.</summary>
    public async Task EndAsync(Guid matchId, MatchEndReason reason, long bytesRelayed, CancellationToken ct = default) =>
        await db.Matches.Where(m => m.Id == matchId && m.EndedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.EndedAt, time.GetUtcNow())
                .SetProperty(m => m.EndReason, reason)
                .SetProperty(m => m.BytesRelayed, bytesRelayed), ct);

    /// <summary>Ends matches left open by a server that stopped (on startup).</summary>
    public async Task<int> EndAbandonedAsync(CancellationToken ct = default) =>
        await db.Matches.Where(m => m.EndedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.EndedAt, time.GetUtcNow())
                .SetProperty(m => m.EndReason, MatchEndReason.Error), ct);

    public async Task<IReadOnlyList<MatchSummaryDto>> HistoryAsync(Guid accountId, int page, int pageSize, CancellationToken ct = default)
    {
        var matches = await db.Matches.AsNoTracking()
            .Include(m => m.Host).Include(m => m.Guest).Include(m => m.Results)
            .Where(m => m.HostId == accountId || m.GuestId == accountId)
            .OrderByDescending(m => m.StartedAt)
            .Skip(page * pageSize).Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(ct);

        return matches.Select(m =>
        {
            bool host = m.HostId == accountId;
            var opponent = (host ? m.Guest : m.Host)!;
            return new MatchSummaryDto(m.Id, opponent.ToDto(), host,
                host ? m.HostGameTitle : m.GuestGameTitle,
                host ? m.GuestGameTitle : m.HostGameTitle,
                m.StartedAt, m.EndedAt, m.EndReason,
                m.Results.OrderBy(r => r.Sequence).Select(r => new MatchResultDto(r.Sequence, r.Kind, r.Payload, r.Verified)).ToList());
        }).ToList();
    }

    public enum ReportOutcome { Recorded, NotFound, NotAPlayer, Conflict }

    /// <summary>Stores one player's view of a game event; the result becomes verified when both views match.</summary>
    public async Task<ReportOutcome> ReportResultAsync(Guid matchId, Guid accountId, ReportResultRequest report, CancellationToken ct = default)
    {
        var match = await db.Matches.FindAsync([matchId], ct);
        if (match is null) return ReportOutcome.NotFound;
        bool host = match.HostId == accountId;
        if (!host && match.GuestId != accountId) return ReportOutcome.NotAPlayer;

        var result = await db.MatchResults.FirstOrDefaultAsync(r => r.MatchId == matchId && r.Sequence == report.Sequence, ct);
        if (result is null)
        {
            result = new MatchResult { MatchId = matchId, Sequence = report.Sequence, Kind = report.Kind };
            db.MatchResults.Add(result);
        }
        else if (result.Kind != report.Kind || (host ? result.HostPayload : result.GuestPayload) is not null)
        {
            return ReportOutcome.Conflict;
        }

        if (host) result.HostPayload = report.Payload;
        else result.GuestPayload = report.Payload;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return ReportOutcome.Conflict; // both players created the row at once; the client retries
        }
        return ReportOutcome.Recorded;
    }

    private static string Truncate(string? text, int max) => text is null ? "" : text.Length > max ? text[..max] : text;

    private static string? CleanSha1(string? sha1) =>
        sha1 is { Length: 40 } && sha1.All(Uri.IsHexDigit) ? sha1.ToLowerInvariant() : null;
}
