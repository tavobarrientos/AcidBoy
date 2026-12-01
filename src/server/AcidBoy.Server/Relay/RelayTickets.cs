using System.Buffers.Text;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using AcidBoy.Server.Auth;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server.Relay;

/// <summary>
/// Single-use tokens that admit one account to one match's relay for a short time. A ticket is
/// <c>matchId | accountId | expiry | HMAC-SHA256</c>, base64url encoded, so the relay can check it
/// without a database lookup.
/// </summary>
public sealed class RelayTickets
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private const int PayloadSize = 16 + 16 + 8;

    private readonly byte[] _key;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new();

    public RelayTickets(IOptions<AuthOptions> options, TimeProvider time)
    {
        // A key separate from the JWT key, so a ticket can never pass as an access token or the reverse.
        _key = HMACSHA256.HashData(options.Value.SigningKeyBytes(), "acidboy-relay-ticket"u8);
        _time = time;
    }

    public string Issue(Guid matchId, Guid accountId)
    {
        Span<byte> ticket = stackalloc byte[PayloadSize + 32];
        matchId.TryWriteBytes(ticket);
        accountId.TryWriteBytes(ticket[16..]);
        BinaryPrimitives.WriteInt64LittleEndian(ticket[32..], (_time.GetUtcNow() + Lifetime).ToUnixTimeMilliseconds());
        HMACSHA256.HashData(_key, ticket[..PayloadSize], ticket[PayloadSize..]);
        return Base64Url.EncodeToString(ticket);
    }

    /// <summary>Checks and consumes a ticket for <paramref name="matchId"/>; returns the account it was issued to.</summary>
    public Guid? Redeem(string? ticket, Guid matchId)
    {
        if (ticket is null) return null;
        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(ticket);
        }
        catch (FormatException)
        {
            return null;
        }
        if (bytes.Length != PayloadSize + 32) return null;

        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(_key, bytes.AsSpan(0, PayloadSize), mac);
        if (!CryptographicOperations.FixedTimeEquals(mac, bytes.AsSpan(PayloadSize))) return null;
        if (new Guid(bytes.AsSpan(0, 16)) != matchId) return null;

        var now = _time.GetUtcNow();
        var expires = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(32)));
        if (expires <= now) return null;

        foreach (var (old, until) in _used)
            if (until <= now) _used.TryRemove(old, out _);
        if (!_used.TryAdd(ticket, expires)) return null; // already used

        return new Guid(bytes.AsSpan(16, 16));
    }
}
