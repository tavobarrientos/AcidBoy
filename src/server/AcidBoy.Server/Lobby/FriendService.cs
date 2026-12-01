using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AcidBoy.Server.Lobby;

public sealed class FriendService(AcidBoyDb db, LobbyState lobby, IHubContext<LobbyHub> hub)
{
    public const int MaxFriends = 200;

    public async Task<IReadOnlyList<FriendDto>> ListAsync(Guid accountId, CancellationToken ct = default)
    {
        var rows = await db.Friendships.AsNoTracking()
            .Include(f => f.Requester).Include(f => f.Addressee)
            .Where(f => f.RequesterId == accountId || f.AddresseeId == accountId)
            .ToListAsync(ct);
        return rows.Select(f => ToDto(f, accountId))
            .OrderBy(f => f.Status == FriendshipStatus.Accepted ? 1 : 0) // requests first
            .ThenBy(f => f.Presence == PresenceStatus.Offline ? 1 : 0)
            .ThenBy(f => f.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<Guid>> FriendIdsAsync(Guid accountId, CancellationToken ct = default) =>
        await db.Friendships.AsNoTracking()
            .Where(f => f.Status == FriendshipStatus.Accepted && (f.RequesterId == accountId || f.AddresseeId == accountId))
            .Select(f => f.RequesterId == accountId ? f.AddresseeId : f.RequesterId)
            .ToListAsync(ct);

    public async Task<bool> AreFriendsAsync(Guid a, Guid b, CancellationToken ct = default) =>
        await db.Friendships.AnyAsync(f => f.Status == FriendshipStatus.Accepted
            && ((f.RequesterId == a && f.AddresseeId == b) || (f.RequesterId == b && f.AddresseeId == a)), ct);

    public enum RequestOutcome { Requested, Accepted, AlreadyFriends, NotFound, Self, TooMany }

    /// <summary>Sends a friend request, or accepts one if the other player already sent one.</summary>
    public async Task<RequestOutcome> RequestAsync(Guid fromId, Guid toId, CancellationToken ct = default)
    {
        if (fromId == toId) return RequestOutcome.Self;
        if (!await db.Accounts.AnyAsync(a => a.Id == toId, ct)) return RequestOutcome.NotFound;

        var existing = await db.Friendships
            .FirstOrDefaultAsync(f => (f.RequesterId == fromId && f.AddresseeId == toId) || (f.RequesterId == toId && f.AddresseeId == fromId), ct);
        if (existing is { Status: FriendshipStatus.Accepted }) return RequestOutcome.AlreadyFriends;
        if (existing is not null && existing.RequesterId == fromId) return RequestOutcome.Requested; // still pending

        RequestOutcome outcome;
        if (existing is not null)
        {
            existing.Status = FriendshipStatus.Accepted;
            outcome = RequestOutcome.Accepted;
        }
        else
        {
            if (await db.Friendships.CountAsync(f => f.RequesterId == fromId || f.AddresseeId == fromId, ct) >= MaxFriends)
                return RequestOutcome.TooMany;
            existing = new Friendship { RequesterId = fromId, AddresseeId = toId, Status = FriendshipStatus.Pending };
            db.Friendships.Add(existing);
            outcome = RequestOutcome.Requested;
        }
        await db.SaveChangesAsync(ct);
        await NotifyBothAsync(existing.Id, ct);
        return outcome;
    }

    /// <summary>Removes a friend, declines a request or withdraws one.</summary>
    public async Task<bool> RemoveAsync(Guid accountId, Guid otherId, CancellationToken ct = default)
    {
        var existing = await db.Friendships
            .FirstOrDefaultAsync(f => (f.RequesterId == accountId && f.AddresseeId == otherId) || (f.RequesterId == otherId && f.AddresseeId == accountId), ct);
        if (existing is null) return false;
        db.Friendships.Remove(existing);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<AccountDto>> SearchAsync(Guid accountId, string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length < 2) return [];
        string pattern = "%" + name.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var found = await db.Accounts.AsNoTracking()
            .Where(a => a.Id != accountId && EF.Functions.ILike(a.DisplayName, pattern))
            .OrderBy(a => a.DisplayName).Take(20)
            .ToListAsync(ct);
        return found.Select(a => a.ToDto()).ToList();
    }

    private async Task NotifyBothAsync(long friendshipId, CancellationToken ct)
    {
        var row = await db.Friendships.AsNoTracking().Include(f => f.Requester).Include(f => f.Addressee)
            .FirstAsync(f => f.Id == friendshipId, ct);
        await hub.Clients.User(row.RequesterId.ToString()).SendAsync(LobbyClient.FriendUpdated, ToDto(row, row.RequesterId), ct);
        await hub.Clients.User(row.AddresseeId.ToString()).SendAsync(LobbyClient.FriendUpdated, ToDto(row, row.AddresseeId), ct);
    }

    private FriendDto ToDto(Friendship f, Guid viewer)
    {
        bool incoming = f.AddresseeId == viewer;
        var other = (incoming ? f.Requester : f.Addressee)!;
        var presence = f.Status == FriendshipStatus.Accepted ? lobby.Presence(other.Id).Status : PresenceStatus.Offline;
        return new FriendDto(other.ToDto(), f.Status, incoming, presence);
    }
}

/// <summary>Tells a player's friends when they come online, go offline, or start or finish a link.</summary>
public sealed class PresenceNotifier(IServiceScopeFactory scopes, LobbyState lobby, IHubContext<LobbyHub> hub, ILogger<PresenceNotifier> log)
{
    public void Start() => lobby.PresenceChanged += id => _ = NotifyAsync(id);

    public async Task NotifyAsync(Guid accountId)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var friends = await scope.ServiceProvider.GetRequiredService<FriendService>().FriendIdsAsync(accountId);
            if (friends.Count == 0) return;
            await hub.Clients.Users(friends.Select(f => f.ToString()).ToList())
                .SendAsync(LobbyClient.PresenceChanged, lobby.Presence(accountId));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not notify the friends of {Account}", accountId);
        }
    }
}
