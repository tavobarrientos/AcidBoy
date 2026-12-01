using System.Collections.Concurrent;
using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace AcidBoy.Server.Matches;

/// <summary>
/// Caches leaderboards for a minute. Each game has a version that <see cref="MatchService"/> bumps
/// when a record in it changes, so a new result shows up at once instead of after the cache expires.
/// </summary>
public sealed class LeaderboardCache(IMemoryCache cache)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, int> _versions = new();

    public string Key(string gameKey, int top) => $"leaderboard:{gameKey}:{top}:{_versions.GetValueOrDefault(gameKey)}";

    public void Invalidate(string gameKey) => _versions.AddOrUpdate(gameKey, 1, (_, v) => v + 1);

    public IMemoryCache Cache => cache;
}

/// <summary>Top players per game, from <see cref="PlayerGameRecord"/>.</summary>
public sealed class LeaderboardService(AcidBoyDb db, LeaderboardCache cache)
{
    /// <summary>Win rate only ranks players with at least this many decided matches.</summary>
    public const int MinMatchesForWinRate = 5;
    public const int MaxTop = 100;

    public async Task<IReadOnlyList<LeaderboardGameDto>> GamesAsync(CancellationToken ct = default)
    {
        var games = await db.PlayerGameRecords.AsNoTracking()
            .GroupBy(r => r.GameKey).Select(g => new { g.Key, Players = g.Count() })
            .OrderByDescending(g => g.Players).ToListAsync(ct);
        return games.Select(g => new LeaderboardGameDto(g.Key, GameKeys.NameOf(g.Key), g.Players)).ToList();
    }

    public async Task<LeaderboardDto> TopAsync(string gameKey, int top, CancellationToken ct = default)
    {
        top = Math.Clamp(top, 1, MaxTop);
        string key = cache.Key(gameKey, top);
        if (cache.Cache.TryGetValue(key, out LeaderboardDto? cached) && cached is not null) return cached;

        // Most wins first; among equal wins, a better win rate (if enough matches), then the most recent.
        var records = await db.PlayerGameRecords.AsNoTracking().Include(r => r.Account)
            .Where(r => r.GameKey == gameKey && r.Wins + r.Losses + r.Draws > 0)
            .OrderByDescending(r => r.Wins).ThenBy(r => r.Losses).ThenByDescending(r => r.LastPlayedAt)
            .Take(MaxTop * 2)
            .ToListAsync(ct);

        static double WinRate(PlayerGameRecord r) => r.Matches == 0 ? 0 : (double)r.Wins / r.Matches;
        var ranked = records
            .OrderByDescending(r => r.Wins)
            .ThenByDescending(r => r.Matches >= MinMatchesForWinRate ? WinRate(r) : 0)
            .ThenByDescending(r => r.LastPlayedAt)
            .Take(top)
            .Select((r, i) => new LeaderboardEntryDto(i + 1, r.Account!.ToDto(), r.Wins, r.Losses, r.Draws, Math.Round(WinRate(r), 3), r.RoundsWon))
            .ToList();

        var board = new LeaderboardDto(gameKey, GameKeys.NameOf(gameKey), ranked);
        cache.Cache.Set(key, board, LeaderboardCache.Lifetime);
        return board;
    }
}
