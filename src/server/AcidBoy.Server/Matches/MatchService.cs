using System.Text.Json;
using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace AcidBoy.Server.Matches;

/// <summary>Creates, ends and lists matches (relayed link sessions), and decides who won them.</summary>
public sealed class MatchService(AcidBoyDb db, TimeProvider time, LeaderboardCache leaderboards)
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

    /// <summary>
    /// Records how a match ended (only the first call has an effect), then decides its outcome from
    /// the verified rounds if no set result decided it already.
    /// </summary>
    public async Task EndAsync(Guid matchId, MatchEndReason reason, long bytesRelayed, Guid? endedBy = null, CancellationToken ct = default)
    {
        int ended = await db.Matches.Where(m => m.Id == matchId && m.EndedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.EndedAt, time.GetUtcNow())
                .SetProperty(m => m.EndReason, reason)
                .SetProperty(m => m.BytesRelayed, bytesRelayed)
                .SetProperty(m => m.EndedById, endedBy), ct);
        if (ended > 0) await UpdateOutcomeAsync(matchId, ct);
    }

    /// <summary>
    /// At startup: decides finished matches that have results but no outcome yet (matches recorded
    /// before outcomes existed). Idempotent; does nothing once every such match is decided.
    /// </summary>
    public async Task<int> BackfillOutcomesAsync(CancellationToken ct = default)
    {
        var ids = await db.Matches.Where(m => m.EndedAt != null && m.DecidedAt == null && m.Results.Any(r => r.Kind != ResultKind.Trade))
            .Select(m => m.Id).ToListAsync(ct);
        foreach (var id in ids) await UpdateOutcomeAsync(id, ct);
        return ids.Count;
    }

    /// <summary>Ends matches left open by a server that stopped (on startup).</summary>
    public async Task<int> EndAbandonedAsync(CancellationToken ct = default)
    {
        var open = await db.Matches.Where(m => m.EndedAt == null).Select(m => m.Id).ToListAsync(ct);
        foreach (var id in open) await EndAsync(id, MatchEndReason.Error, 0, null, ct);
        return open.Count;
    }

    // ------------------------------------------------------------------ outcomes

    /// <summary>A verified Battle or Set payload.</summary>
    private sealed record PvpResult(ResultKind Kind, string Game, string Winner);

    /// <summary>Older payloads have no "game"; infer it from the cartridge title the host had loaded.</summary>
    private static string InferGameKey(Match match) => match.HostGameTitle switch
    {
        "POKEMON RED" or "POKEMON BLUE" or "POKEMON YELLOW" => GameKeys.PokemonGen1,
        "POKEMON_GLD" or "POKEMON_SLV" or "PM_CRYSTAL" => GameKeys.PokemonGen2,
        "POKEMON EMER" => GameKeys.PokemonGen3,
        "TETRIS" => GameKeys.Tetris,
        "DR.MARIO" or "DR. MARIO" => GameKeys.DrMario,
        _ => "unknown",
    };

    private static PvpResult? ParsePvp(MatchResult result, Match match)
    {
        if (!result.Verified || result.Kind is not (ResultKind.Battle or ResultKind.Set)) return null;
        try
        {
            using var doc = JsonDocument.Parse(result.Payload);
            var root = doc.RootElement;
            string? winner = root.TryGetProperty("winner", out var w) ? w.GetString() : null;
            string game = root.TryGetProperty("game", out var g) && g.GetString() is { Length: > 0 and <= 32 } key ? key : InferGameKey(match);
            return winner is PvpPayload.Host or PvpPayload.Guest or PvpPayload.Draw ? new PvpResult(result.Kind, game, winner) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Recomputes a match's score and winner from its verified results. A verified Set result
    /// decides it at once; otherwise it is decided when it ends, by who won more verified rounds.
    /// One-sided (unverified) results never count. Records of both players are rebuilt when the
    /// outcome changes.
    /// </summary>
    public async Task UpdateOutcomeAsync(Guid matchId, CancellationToken ct = default)
    {
        var match = await db.Matches.Include(m => m.Results).FirstOrDefaultAsync(m => m.Id == matchId, ct);
        if (match is null) return;

        var pvp = match.Results.OrderBy(r => r.Sequence).Select(r => ParsePvp(r, match)).OfType<PvpResult>().ToList();
        var rounds = pvp.Where(r => r.Kind == ResultKind.Battle).ToList();
        var set = pvp.LastOrDefault(r => r.Kind == ResultKind.Set);
        string? gameKey = pvp.FirstOrDefault()?.Game;
        int hostWins = rounds.Count(r => r.Winner == PvpPayload.Host);
        int guestWins = rounds.Count(r => r.Winner == PvpPayload.Guest);
        int draws = rounds.Count(r => r.Winner == PvpPayload.Draw);
        bool decided = set is not null || (match.EndedAt is not null && rounds.Count > 0);

        string winnerSide = set?.Winner ?? (hostWins > guestWins ? PvpPayload.Host : guestWins > hostWins ? PvpPayload.Guest : PvpPayload.Draw);
        Guid? winner = !decided ? null : winnerSide switch
        {
            PvpPayload.Host => match.HostId,
            PvpPayload.Guest => match.GuestId,
            _ => null,
        };

        string? oldKey = match.DecidedAt is null ? null : match.GameKey;
        bool changed = match.GameKey != gameKey || match.HostWins != hostWins || match.GuestWins != guestWins || match.Draws != draws
                       || match.WinnerId != winner || (match.DecidedAt is not null) != decided;
        if (!changed) return;

        match.GameKey = gameKey;
        match.HostWins = hostWins;
        match.GuestWins = guestWins;
        match.Draws = draws;
        match.WinnerId = winner;
        match.DecidedAt = decided ? match.DecidedAt ?? time.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);

        foreach (var key in new[] { oldKey, decided ? gameKey : null }.OfType<string>().Distinct())
        {
            await RebuildRecordAsync(match.HostId, key, ct);
            await RebuildRecordAsync(match.GuestId, key, ct);
            leaderboards.Invalidate(key);
        }
    }

    /// <summary>Recomputes one player's record in one game from their decided matches (idempotent).</summary>
    private async Task RebuildRecordAsync(Guid accountId, string gameKey, CancellationToken ct)
    {
        var rows = await db.Matches.AsNoTracking()
            .Where(m => m.GameKey == gameKey && m.DecidedAt != null && (m.HostId == accountId || m.GuestId == accountId))
            .Select(m => new { m.HostId, m.WinnerId, m.HostWins, m.GuestWins, m.DecidedAt })
            .ToListAsync(ct);

        for (int attempt = 0; ; attempt++)
        {
            var record = await db.PlayerGameRecords.FirstOrDefaultAsync(r => r.AccountId == accountId && r.GameKey == gameKey, ct);
            if (record is null && rows.Count == 0) return;
            if (record is null)
            {
                record = new PlayerGameRecord { AccountId = accountId, GameKey = gameKey };
                db.PlayerGameRecords.Add(record);
            }
            record.Wins = rows.Count(r => r.WinnerId == accountId);
            record.Losses = rows.Count(r => r.WinnerId is not null && r.WinnerId != accountId);
            record.Draws = rows.Count(r => r.WinnerId is null);
            record.RoundsWon = rows.Sum(r => r.HostId == accountId ? r.HostWins : r.GuestWins);
            record.RoundsLost = rows.Sum(r => r.HostId == accountId ? r.GuestWins : r.HostWins);
            record.LastPlayedAt = rows.Count == 0 ? record.LastPlayedAt : rows.Max(r => r.DecidedAt!.Value);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                db.ChangeTracker.Clear(); // both players' reports rebuilt the same new record at once
            }
        }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>How <paramref name="match"/> looks to <paramref name="viewerId"/> (one of its players).</summary>
    public static MatchSummaryDto ToSummary(Match match, Guid viewerId)
    {
        bool host = match.HostId == viewerId;
        var opponent = (host ? match.Guest : match.Host)!;
        var outcome = match.DecidedAt is null ? MatchOutcome.Undecided
            : match.WinnerId is null ? MatchOutcome.Draw
            : match.WinnerId == viewerId ? MatchOutcome.Won : MatchOutcome.Lost;
        return new MatchSummaryDto(match.Id, opponent.ToDto(), host,
            host ? match.HostGameTitle : match.GuestGameTitle,
            host ? match.GuestGameTitle : match.HostGameTitle,
            match.StartedAt, match.EndedAt, match.EndReason,
            match.Results.OrderBy(r => r.Sequence).Select(r => new MatchResultDto(r.Sequence, r.Kind, r.Payload, r.Verified)).ToList(),
            match.GameKey, outcome,
            host ? match.HostWins : match.GuestWins,
            host ? match.GuestWins : match.HostWins,
            match.Draws);
    }

    public async Task<IReadOnlyList<MatchSummaryDto>> HistoryAsync(Guid accountId, int page, int pageSize, CancellationToken ct = default)
    {
        var matches = await db.Matches.AsNoTracking()
            .Include(m => m.Host).Include(m => m.Guest).Include(m => m.Results)
            .Where(m => m.HostId == accountId || m.GuestId == accountId)
            .OrderByDescending(m => m.StartedAt)
            .Skip(page * pageSize).Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(ct);
        return matches.Select(m => ToSummary(m, accountId)).ToList();
    }

    /// <summary>One match in full, for one of its two players (null for anyone else).</summary>
    public async Task<MatchDetailDto?> DetailAsync(Guid accountId, Guid matchId, CancellationToken ct = default)
    {
        var m = await db.Matches.AsNoTracking()
            .Include(x => x.Host).Include(x => x.Guest).Include(x => x.Results)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == matchId && (x.HostId == accountId || x.GuestId == accountId), ct);
        if (m is null) return null;
        var endedBy = m.EndedById == m.HostId ? m.Host : m.EndedById == m.GuestId ? m.Guest : null;
        return new MatchDetailDto(ToSummary(m, accountId), m.Host!.ToDto(), m.Guest!.ToDto(), m.HostRomSha1, m.GuestRomSha1,
            m.ConnectedAt, endedBy?.ToDto(), m.BytesRelayed);
    }

    public async Task<IReadOnlyList<PlayerRecordDto>> RecordsAsync(Guid accountId, CancellationToken ct = default)
    {
        var records = await db.PlayerGameRecords.AsNoTracking().Where(r => r.AccountId == accountId)
            .OrderByDescending(r => r.LastPlayedAt).ToListAsync(ct);
        return records.Select(r => new PlayerRecordDto(r.GameKey, GameKeys.NameOf(r.GameKey), r.Wins, r.Losses, r.Draws,
            r.RoundsWon, r.RoundsLost, r.LastPlayedAt)).ToList();
    }

    // ------------------------------------------------------------------ reporting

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

        db.ChangeTracker.Clear(); // re-read the stored (normalized) payloads before comparing them
        await UpdateOutcomeAsync(matchId, ct);
        return ReportOutcome.Recorded;
    }

    private static string Truncate(string? text, int max) => text is null ? "" : text.Length > max ? text[..max] : text;

    private static string? CleanSha1(string? sha1) =>
        sha1 is { Length: 40 } && sha1.All(Uri.IsHexDigit) ? sha1.ToLowerInvariant() : null;
}
