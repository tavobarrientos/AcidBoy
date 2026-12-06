using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using AcidBoy.Online;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using AcidBoy.Server.Lobby;
using AcidBoy.Server.Matches;
using AcidBoy.Server.Relay;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AcidBoy.Server.Admin;

/// <summary>A dashboard action was refused; the message is shown to the staff member.</summary>
public sealed class AdminException(string message) : Exception(message);

/// <summary>
/// Everything the admin dashboard reads and does. Each method first re-reads the acting account
/// from the database and checks its role: a dashboard page (a Blazor circuit) stays open after a
/// role is revoked, so the sign-in check alone is not enough. Every change writes an
/// <see cref="AuditEntry"/> in the same save.
/// </summary>
public sealed partial class AdminService(AcidBoyDb db, LobbyState lobby, LinkRelay relay, MatchService matches,
    LeaderboardService leaderboards, TokenService tokens, ModerationCache moderation, AdminRateLimiter limiter, TimeProvider time,
    PasswordAccounts passwords, Microsoft.Extensions.Options.IOptions<AuthOptions> auth, ILogger<AdminService> log)
{
    public const int MaxReasonLength = 300;

    // ------------------------------------------------------------------ who is acting

    /// <summary>The signed-in staff account, checked against <paramref name="minimum"/>.</summary>
    public async Task<Account> ActorAsync(ClaimsPrincipal user, AccountRole minimum = AccountRole.Moderator)
    {
        if (user.FindFirstValue(JwtRegisteredClaimNames.Sub) is not { } sub || !Guid.TryParse(sub, out var id))
            throw new AdminException("You are not signed in.");
        // A dashboard page keeps this context for its whole life: forget earlier reads so roles,
        // bans and everything else are current, never cached copies.
        db.ChangeTracker.Clear();
        var actor = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id) ?? throw new AdminException("Your account no longer exists.");
        if (actor.IsBanned(Now) || actor.Role < AccountRole.Moderator) throw new AdminException("You no longer have access to the dashboard.");
        if (actor.Role < minimum) throw new AdminException($"Only {minimum}s can do that.");
        return actor;
    }

    private DateTimeOffset Now => time.GetUtcNow();

    private async Task<(Account Actor, Account Target)> ActOnAsync(ClaimsPrincipal user, Guid targetId)
    {
        var actor = await ActorAsync(user);
        limiter.Check(actor.Id);
        if (targetId == actor.Id) throw new AdminException("You can't moderate yourself.");
        var target = await db.Accounts.FirstOrDefaultAsync(a => a.Id == targetId) ?? throw new AdminException("That player doesn't exist.");
        if (target.Role >= AccountRole.Moderator && actor.Role < AccountRole.Admin)
            throw new AdminException("Only Admins can moderate staff.");
        if (target.Role == AccountRole.Admin)
            throw new AdminException("Admins can't be moderated; change their role first (Roles page).");
        return (actor, target);
    }

    private void Audit(Account actor, string action, Account? target, string targetText, object details) =>
        db.AuditLog.Add(new AuditEntry
        {
            ActorId = actor.Id,
            Action = action,
            TargetAccountId = target?.Id,
            Target = Truncate(targetText, 128),
            Details = JsonSerializer.Serialize(details),
            At = Now,
        });

    private static string CleanReason(string? reason)
    {
        string text = new((reason ?? "").Where(c => !char.IsControl(c)).ToArray());
        return Truncate(text.Trim(), MaxReasonLength);
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;

    // ------------------------------------------------------------------ overview & live

    public sealed record DayCount(DateOnly Day, int Count);
    public sealed record NamedCount(string Name, int Count);

    public sealed record Overview(int Online, int InLobbies, int ActiveMatches, int Accounts, int Staff, int Banned,
        IReadOnlyList<DayCount> MatchesPerDay, IReadOnlyList<DayCount> SignUpsPerDay,
        IReadOnlyList<NamedCount> EndReasons, IReadOnlyList<NamedCount> TopGames,
        int MatchesWithDetection, int MatchesWithoutDetection, IReadOnlyList<NamedCount> PopularWithoutDetection);

    public async Task<Overview> OverviewAsync(ClaimsPrincipal user)
    {
        await ActorAsync(user);
        var snapshot = lobby.TakeSnapshot();
        var since = Now.AddDays(-29).UtcDateTime.Date;
        var sinceOffset = new DateTimeOffset(since, TimeSpan.Zero);

        var matchDays = await db.Matches.AsNoTracking().Where(m => m.StartedAt >= sinceOffset).Select(m => m.StartedAt).ToListAsync();
        var signUps = await db.Accounts.AsNoTracking().Where(a => a.CreatedAt >= sinceOffset).Select(a => a.CreatedAt).ToListAsync();
        var reasons = await db.Matches.AsNoTracking().Where(m => m.StartedAt >= sinceOffset && m.EndReason != null)
            .GroupBy(m => m.EndReason).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var games = await db.Matches.AsNoTracking().Where(m => m.StartedAt >= sinceOffset)
            .Select(m => new { m.HostGameTitle, m.GuestGameTitle }).ToListAsync();

        static IReadOnlyList<DayCount> PerDay(IEnumerable<DateTimeOffset> times, DateTime from) =>
            Enumerable.Range(0, 30).Select(i => DateOnly.FromDateTime(from.AddDays(i)))
                .GroupJoin(times.Select(t => DateOnly.FromDateTime(t.UtcDateTime)), d => d, t => t, (d, ts) => new DayCount(d, ts.Count()))
                .ToList();

        return new Overview(
            snapshot.Users.Count,
            snapshot.Users.Count(u => u.Lobby is not null),
            relay.ActiveSessions,
            await db.Accounts.CountAsync(),
            await db.Accounts.CountAsync(a => a.Role >= AccountRole.Moderator),
            await db.Accounts.CountAsync(a => a.BannedUntil != null && a.BannedUntil > Now),
            PerDay(matchDays, since),
            PerDay(signUps, since),
            reasons.Select(r => new NamedCount(r.Key?.ToString() ?? "-", r.Count)).OrderByDescending(r => r.Count).ToList(),
            games.SelectMany(g => new[] { g.HostGameTitle, g.GuestGameTitle }).Where(t => t.Length > 0)
                .GroupBy(t => t).Select(g => new NamedCount(g.Key, g.Count())).OrderByDescending(g => g.Count).Take(8).ToList(),
            await db.Matches.CountAsync(m => m.StartedAt >= sinceOffset && m.GameKey != null),
            await db.Matches.CountAsync(m => m.StartedAt >= sinceOffset && m.GameKey == null && m.ConnectedAt != null),
            await PopularWithoutDetectionAsync(sinceOffset));
    }

    /// <summary>Games played over the link that produced no detected result: candidates for the next tracker.</summary>
    private async Task<IReadOnlyList<NamedCount>> PopularWithoutDetectionAsync(DateTimeOffset since)
    {
        var titles = await db.Matches.AsNoTracking()
            .Where(m => m.StartedAt >= since && m.GameKey == null && m.ConnectedAt != null && m.HostGameTitle != "")
            .GroupBy(m => m.HostGameTitle).Select(g => new { g.Key, Count = g.Count() })
            .OrderByDescending(g => g.Count).Take(8).ToListAsync();
        return titles.Select(t => new NamedCount(t.Key, t.Count)).ToList();
    }

    public sealed record LiveView(LobbyState.Snapshot Lobby, IReadOnlyList<LinkRelay.SessionInfo> Matches, IReadOnlyDictionary<Guid, string> Names);

    public async Task<LiveView> LiveAsync(ClaimsPrincipal user)
    {
        await ActorAsync(user);
        var snapshot = lobby.TakeSnapshot();
        var sessions = relay.Snapshot();
        var names = snapshot.Users.ToDictionary(u => u.Account.Id, u => u.Account.DisplayName);
        var missing = sessions.SelectMany(s => new[] { s.FirstAccount, s.SecondAccount ?? Guid.Empty })
            .Where(id => id != Guid.Empty && !names.ContainsKey(id)).Distinct().ToList();
        if (missing.Count > 0)
            foreach (var a in await db.Accounts.AsNoTracking().Where(a => missing.Contains(a.Id)).Select(a => new { a.Id, a.DisplayName }).ToListAsync())
                names[a.Id] = a.DisplayName;
        return new LiveView(snapshot, sessions, names);
    }

    // ------------------------------------------------------------------ players

    public sealed record PlayerRow(Guid Id, string DisplayName, AccountRole Role, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt,
        bool Online, DateTimeOffset? BannedUntil, DateTimeOffset? MutedUntil);

    public async Task<IReadOnlyList<PlayerRow>> SearchPlayersAsync(ClaimsPrincipal user, string? query, int take = 50)
    {
        await ActorAsync(user);
        var online = lobby.TakeSnapshot().Users.Select(u => u.Account.Id).ToHashSet();
        var accounts = db.Accounts.AsNoTracking();
        query = query?.Trim();
        if (!string.IsNullOrEmpty(query))
        {
            if (Guid.TryParse(query, out var id)) accounts = accounts.Where(a => a.Id == id);
            else
            {
                string pattern = "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                accounts = accounts.Where(a => EF.Functions.ILike(a.DisplayName, pattern));
            }
        }
        var rows = await accounts.OrderByDescending(a => a.LastSeenAt).Take(take).ToListAsync();
        return rows.Select(a => new PlayerRow(a.Id, a.DisplayName, a.Role, a.CreatedAt, a.LastSeenAt, online.Contains(a.Id),
            a.IsBanned(Now) ? a.BannedUntil : null, a.IsMuted(Now) ? a.MutedUntil : null)).ToList();
    }

    public sealed record PlayerProfile(Account Account, IReadOnlyList<string> Logins, bool Online, string? Lobby, int Friends,
        IReadOnlyList<MatchSummaryDto> RecentMatches, IReadOnlyList<AuditRow> History, IReadOnlyList<PlayerRecordDto> Records);

    public async Task<PlayerProfile?> ProfileAsync(ClaimsPrincipal user, Guid id)
    {
        var actor = await ActorAsync(user);
        var account = await db.Accounts.AsNoTracking().Include(a => a.Logins).FirstOrDefaultAsync(a => a.Id == id);
        if (account is null) return null;
        var live = lobby.TakeSnapshot().Users.FirstOrDefault(u => u.Account.Id == id);
        int friends = await db.Friendships.CountAsync(f => f.Status == FriendshipStatus.Accepted && (f.RequesterId == id || f.AddresseeId == id));
        var history = await AuditQuery(actor).Where(e => e.TargetAccountId == id).OrderByDescending(e => e.At).Take(20).ToListAsync();
        return new PlayerProfile(account, account.Logins.Select(l => $"{l.Provider}:{l.ProviderUserId}").ToList(), live is not null,
            live?.Lobby, friends, await matches.HistoryAsync(id, 0, 10), history.Select(ToRow).ToList(), await matches.RecordsAsync(id));
    }

    // ------------------------------------------------------------------ matches

    public sealed record MatchFilter(string? Player = null, string? GameKey = null, string? Outcome = null, MatchEndReason? EndReason = null,
        DateOnly? From = null, DateOnly? To = null);

    public sealed record MatchRow(Guid Id, Guid HostId, string HostName, Guid GuestId, string GuestName, string HostGame, string GuestGame,
        string? GameKey, int HostWins, int GuestWins, int Draws, Guid? WinnerId, bool Decided, DateTimeOffset StartedAt,
        DateTimeOffset? EndedAt, MatchEndReason? EndReason);

    /// <summary>Matches, newest first. Outcome is "decided", "draw", "undecided" or "live".</summary>
    public async Task<IReadOnlyList<MatchRow>> MatchesAsync(ClaimsPrincipal user, MatchFilter filter, int page = 0, int pageSize = 50)
    {
        await ActorAsync(user);
        var query = db.Matches.AsNoTracking().AsQueryable();
        if (filter.Player?.Trim() is { Length: > 0 } player)
        {
            if (Guid.TryParse(player, out var id)) query = query.Where(m => m.HostId == id || m.GuestId == id);
            else
            {
                string pattern = "%" + player.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                query = query.Where(m => EF.Functions.ILike(m.Host!.DisplayName, pattern) || EF.Functions.ILike(m.Guest!.DisplayName, pattern));
            }
        }
        if (filter.GameKey is { Length: > 0 } key) query = key == "none" ? query.Where(m => m.GameKey == null) : query.Where(m => m.GameKey == key);
        query = filter.Outcome switch
        {
            "decided" => query.Where(m => m.DecidedAt != null && m.WinnerId != null),
            "draw" => query.Where(m => m.DecidedAt != null && m.WinnerId == null),
            "undecided" => query.Where(m => m.DecidedAt == null && m.EndedAt != null),
            "live" => query.Where(m => m.EndedAt == null),
            _ => query,
        };
        if (filter.EndReason is { } reason) query = query.Where(m => m.EndReason == reason);
        if (filter.From is { } from) query = query.Where(m => m.StartedAt >= new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        if (filter.To is { } to) query = query.Where(m => m.StartedAt < new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));

        return await query.OrderByDescending(m => m.StartedAt).Skip(page * pageSize).Take(pageSize)
            .Select(m => new MatchRow(m.Id, m.HostId, m.Host!.DisplayName, m.GuestId, m.Guest!.DisplayName, m.HostGameTitle, m.GuestGameTitle,
                m.GameKey, m.HostWins, m.GuestWins, m.Draws, m.WinnerId, m.DecidedAt != null, m.StartedAt, m.EndedAt, m.EndReason))
            .ToListAsync();
    }

    public sealed record ResultRow(int Sequence, ResultKind Kind, string? HostPayload, string? GuestPayload, bool Verified, DateTimeOffset At);

    public sealed record MatchView(Data.Match Match, Account Host, Account Guest, Account? EndedBy, Account? Winner,
        IReadOnlyList<ResultRow> Results, IReadOnlyList<AuditRow> Moderation, LinkRelay.SessionInfo? Live);

    public async Task<MatchView?> MatchAsync(ClaimsPrincipal user, Guid id)
    {
        var actor = await ActorAsync(user);
        var match = await db.Matches.AsNoTracking().Include(m => m.Host).Include(m => m.Guest).Include(m => m.Results)
            .AsSplitQuery().FirstOrDefaultAsync(m => m.Id == id);
        if (match is null) return null;
        Account? Who(Guid? accountId) => accountId == match.HostId ? match.Host : accountId == match.GuestId ? match.Guest : null;

        // Staff actions on either player while the match was on.
        var until = match.EndedAt ?? Now;
        var moderation = await AuditQuery(actor)
            .Where(e => (e.TargetAccountId == match.HostId || e.TargetAccountId == match.GuestId) && e.At >= match.StartedAt && e.At <= until)
            .OrderBy(e => e.At).ToListAsync();

        return new MatchView(match, match.Host!, match.Guest!, Who(match.EndedById), Who(match.WinnerId),
            match.Results.OrderBy(r => r.Sequence).Select(r => new ResultRow(r.Sequence, r.Kind, r.HostPayload, r.GuestPayload, r.Verified, r.CreatedAt)).ToList(),
            moderation.Select(ToRow).ToList(),
            relay.Snapshot().FirstOrDefault(s => s.MatchId == id));
    }

    // ------------------------------------------------------------------ leaderboards

    public async Task<IReadOnlyList<LeaderboardGameDto>> LeaderboardGamesAsync(ClaimsPrincipal user)
    {
        await ActorAsync(user);
        return await leaderboards.GamesAsync();
    }

    public async Task<LeaderboardDto> LeaderboardAsync(ClaimsPrincipal user, string gameKey, int top = 50)
    {
        await ActorAsync(user);
        return await leaderboards.TopAsync(gameKey, top);
    }

    // ------------------------------------------------------------------ moderation

    public async Task KickAsync(ClaimsPrincipal user, Guid targetId, string? reason)
    {
        var (actor, target) = await ActOnAsync(user, targetId);
        reason = CleanReason(reason);
        bool kicked = await lobby.KickFromLobbyAsync(target.Id, Notice("You were removed from the lobby by a moderator", reason));
        if (!kicked) throw new AdminException($"{target.DisplayName} is not in a channel or room.");
        Audit(actor, AuditActions.Kick, target, target.DisplayName, new { reason });
        await db.SaveChangesAsync();
    }

    public async Task MuteAsync(ClaimsPrincipal user, Guid targetId, TimeSpan? duration, string? reason)
    {
        var (actor, target) = await ActOnAsync(user, targetId);
        reason = CleanReason(reason);
        var until = duration is { } d ? Now + d : AccountBannedException.Permanent;
        target.MutedUntil = until;
        target.MuteReason = reason;
        Audit(actor, AuditActions.Mute, target, target.DisplayName, new { reason, until });
        await db.SaveChangesAsync();
        lobby.SetMute(target.Id, until, reason);
        await lobby.NoticeAsync(target.Id, Notice(duration is null ? "You were muted" : $"You were muted for {Describe(duration.Value)}", reason));
    }

    public async Task UnmuteAsync(ClaimsPrincipal user, Guid targetId)
    {
        var (actor, target) = await ActOnAsync(user, targetId);
        target.MutedUntil = null;
        target.MuteReason = null;
        Audit(actor, AuditActions.Unmute, target, target.DisplayName, new { });
        await db.SaveChangesAsync();
        lobby.SetMute(target.Id, null, null);
        await lobby.NoticeAsync(target.Id, "You can chat again.");
    }

    /// <summary>Bans for <paramref name="duration"/> (null: permanently): signs the player out everywhere and ends their links.</summary>
    public async Task BanAsync(ClaimsPrincipal user, Guid targetId, TimeSpan? duration, string? reason)
    {
        var (actor, target) = await ActOnAsync(user, targetId);
        reason = CleanReason(reason);
        var until = duration is { } d ? Now + d : AccountBannedException.Permanent;
        target.BannedUntil = until;
        target.BanReason = reason;
        Audit(actor, AuditActions.Ban, target, target.DisplayName, new { reason, until });
        await db.SaveChangesAsync();

        moderation.Invalidate(target.Id);
        await tokens.RevokeAllAsync(target.Id);
        int links = relay.EndMatchesFor(target.Id);
        await lobby.DisconnectAccountAsync(target.Id, AccountBannedException.Describe(until, reason));
        log.LogWarning("{Actor} banned {Target} until {Until} ({Links} links ended)", actor.DisplayName, target.DisplayName, until, links);
    }

    public async Task UnbanAsync(ClaimsPrincipal user, Guid targetId)
    {
        var (actor, target) = await ActOnAsync(user, targetId);
        target.BannedUntil = null;
        target.BanReason = null;
        Audit(actor, AuditActions.Unban, target, target.DisplayName, new { });
        await db.SaveChangesAsync();
        moderation.Invalidate(target.Id);
    }

    private static string Notice(string what, string reason) => reason.Length == 0 ? what + "." : $"{what}: {reason}";

    public static string Describe(TimeSpan duration) =>
        duration.TotalDays >= 1 ? $"{duration.TotalDays:0.#} day{(duration.TotalDays == 1 ? "" : "s")}"
        : duration.TotalHours >= 1 ? $"{duration.TotalHours:0.#} hour{(duration.TotalHours == 1 ? "" : "s")}"
        : $"{Math.Max(1, (int)duration.TotalMinutes)} minutes";

    // ------------------------------------------------------------------ password accounts (Admin)

    public bool PasswordsEnabled => auth.Value.Passwords.Enabled;

    /// <summary>A new password account and its temporary password, shown once.</summary>
    public sealed record CreatedAccount(Guid Id, string UserName, string Password);

    /// <summary>Creates a password account (the way in when registration is closed).</summary>
    public async Task<CreatedAccount> CreatePasswordAccountAsync(ClaimsPrincipal user, string? userName)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        if (!PasswordsEnabled) throw new AdminException("Password accounts are turned off on this server (Auth:Passwords:Enabled).");
        string password = PasswordAccounts.TemporaryPassword();
        var result = await passwords.RegisterAsync(userName, password, byStaff: true);
        if (!result.Succeeded) throw new AdminException(result.Error!);
        PasswordAccounts.ValidateUserName(userName, out string normalized);
        Audit(actor, AuditActions.PasswordCreate, result.Account, result.Account!.DisplayName, new { userName = normalized });
        await db.SaveChangesAsync();
        return new CreatedAccount(result.Account.Id, normalized, password);
    }

    /// <summary>Gives a password account a new temporary password (shown once) and signs it out everywhere.</summary>
    public async Task<string> ResetPasswordAsync(ClaimsPrincipal user, Guid targetId)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        var target = await db.Accounts.FirstOrDefaultAsync(a => a.Id == targetId) ?? throw new AdminException("That player doesn't exist.");
        string password = PasswordAccounts.TemporaryPassword();
        if (await passwords.ResetAsync(targetId, password) is null) throw new AdminException("This player has no password account.");
        await tokens.RevokeAllAsync(targetId);
        Audit(actor, AuditActions.PasswordReset, target, target.DisplayName, new { });
        await db.SaveChangesAsync();
        return password;
    }

    // ------------------------------------------------------------------ roles (Admin)

    public sealed record StaffRow(Guid Id, string DisplayName, AccountRole Role, DateTimeOffset LastSeenAt);

    public async Task<IReadOnlyList<StaffRow>> StaffAsync(ClaimsPrincipal user)
    {
        await ActorAsync(user, AccountRole.Admin);
        return await db.Accounts.AsNoTracking().Where(a => a.Role >= AccountRole.Moderator)
            .OrderByDescending(a => a.Role).ThenBy(a => a.DisplayName)
            .Select(a => new StaffRow(a.Id, a.DisplayName, a.Role, a.LastSeenAt)).ToListAsync();
    }

    public async Task SetRoleAsync(ClaimsPrincipal user, Guid targetId, AccountRole role)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        if (targetId == actor.Id) throw new AdminException("You can't change your own role.");
        if (!Enum.IsDefined(role)) throw new AdminException("Unknown role.");
        var target = await db.Accounts.FirstOrDefaultAsync(a => a.Id == targetId) ?? throw new AdminException("That player doesn't exist.");
        if (target.Role == role) return;
        if (target.Role == AccountRole.Admin && role < AccountRole.Admin
            && await db.Accounts.CountAsync(a => a.Role == AccountRole.Admin) <= 1)
            throw new AdminException("You can't remove the last Admin.");

        var old = target.Role;
        target.Role = role;
        Audit(actor, role > old ? AuditActions.GrantRole : AuditActions.RevokeRole, target, target.DisplayName,
            new { from = old.ToString(), to = role.ToString() });
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ channels (Admin to change)

    public async Task<IReadOnlyList<ChannelDto>> ChannelsAsync(ClaimsPrincipal user)
    {
        await ActorAsync(user);
        var channels = await db.Channels.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync();
        return channels.Select(c => new ChannelDto(c.Id, c.Name, c.Description, lobby.MemberCount(LobbyState.ChannelTarget(c.Id)))).ToList();
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$")]
    private static partial Regex ChannelIdPattern();

    public async Task CreateChannelAsync(ClaimsPrincipal user, string id, string name, string? description)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        id = id.Trim().ToLowerInvariant();
        if (!ChannelIdPattern().IsMatch(id)) throw new AdminException("The id must be 2-32 lowercase letters, digits or dashes.");
        name = Truncate(name.Trim(), 64);
        if (name.Length == 0) throw new AdminException("Enter a name.");
        if (await db.Channels.AnyAsync(c => c.Id == id)) throw new AdminException("A channel with that id exists.");
        int order = (await db.Channels.MaxAsync(c => (int?)c.SortOrder) ?? -1) + 1;
        db.Channels.Add(new Channel { Id = id, Name = name, Description = Truncate(description?.Trim() ?? "", 256), SortOrder = order });
        Audit(actor, AuditActions.ChannelCreate, null, id, new { name, description });
        await db.SaveChangesAsync();
    }

    public async Task UpdateChannelAsync(ClaimsPrincipal user, string id, string name, string? description)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        var channel = await db.Channels.FindAsync(id) ?? throw new AdminException("No such channel.");
        name = Truncate(name.Trim(), 64);
        if (name.Length == 0) throw new AdminException("Enter a name.");
        Audit(actor, AuditActions.ChannelUpdate, null, id, new { from = new { channel.Name, channel.Description }, to = new { name, description } });
        channel.Name = name;
        channel.Description = Truncate(description?.Trim() ?? "", 256);
        await db.SaveChangesAsync();
        lobby.RenameChannel(id, name);
    }

    /// <summary>Moves a channel up (-1) or down (+1) in the list players see.</summary>
    public async Task MoveChannelAsync(ClaimsPrincipal user, string id, int direction)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        var channels = await db.Channels.OrderBy(c => c.SortOrder).ToListAsync();
        int index = channels.FindIndex(c => c.Id == id);
        int other = index + Math.Sign(direction);
        if (index < 0 || other < 0 || other >= channels.Count) return;
        (channels[index], channels[other]) = (channels[other], channels[index]);
        for (int i = 0; i < channels.Count; i++) channels[i].SortOrder = i;
        Audit(actor, AuditActions.ChannelReorder, null, id, new { direction });
        await db.SaveChangesAsync();
    }

    public async Task DeleteChannelAsync(ClaimsPrincipal user, string id)
    {
        var actor = await ActorAsync(user, AccountRole.Admin);
        limiter.Check(actor.Id);
        var channel = await db.Channels.FindAsync(id) ?? throw new AdminException("No such channel.");
        db.Channels.Remove(channel);
        Audit(actor, AuditActions.ChannelDelete, null, id, new { channel.Name });
        await db.SaveChangesAsync();
        await lobby.CloseChannelAsync(id, $"The channel \"{channel.Name}\" was closed.");
    }

    // ------------------------------------------------------------------ audit

    public sealed record AuditRow(DateTimeOffset At, Guid ActorId, string ActorName, string Action, Guid? TargetAccountId, string Target, string Details);

    /// <summary>Admins see everything; moderators only their own actions.</summary>
    private IQueryable<AuditEntry> AuditQuery(Account actor)
    {
        var query = db.AuditLog.AsNoTracking().Include(e => e.Actor).AsQueryable();
        return actor.Role >= AccountRole.Admin ? query : query.Where(e => e.ActorId == actor.Id);
    }

    public async Task<IReadOnlyList<AuditRow>> AuditAsync(ClaimsPrincipal user, int page = 0, int pageSize = 50)
    {
        var actor = await ActorAsync(user);
        var rows = await AuditQuery(actor).OrderByDescending(e => e.At).Skip(page * pageSize).Take(pageSize).ToListAsync();
        return rows.Select(ToRow).ToList();
    }

    private static AuditRow ToRow(AuditEntry e) =>
        new(e.At, e.ActorId, e.Actor?.DisplayName ?? "?", e.Action, e.TargetAccountId, e.Target, e.Details);
}

/// <summary>At most 30 dashboard changes per staff member per minute (guards against runaway clicks or scripts).</summary>
public sealed class AdminRateLimiter(TimeProvider time)
{
    private const int PerMinute = 30;
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _recent = new();

    public void Check(Guid actorId)
    {
        var queue = _recent.GetOrAdd(actorId, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            var now = time.GetUtcNow();
            while (queue.TryPeek(out var at) && now - at > TimeSpan.FromMinutes(1)) queue.Dequeue();
            if (queue.Count >= PerMinute) throw new AdminException("Too many changes in a minute; wait a moment.");
            queue.Enqueue(now);
        }
    }
}
