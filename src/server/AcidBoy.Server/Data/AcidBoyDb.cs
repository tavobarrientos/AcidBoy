using Microsoft.EntityFrameworkCore;

namespace AcidBoy.Server.Data;

public sealed class AcidBoyDb(DbContextOptions<AcidBoyDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordCredential> PasswordCredentials => Set<PasswordCredential>();
    public DbSet<Channel> Channels => Set<Channel>();
    public DbSet<Friendship> Friendships => Set<Friendship>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchResult> MatchResults => Set<MatchResult>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<PlayerGameRecord> PlayerGameRecords => Set<PlayerGameRecord>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>(e =>
        {
            e.Property(a => a.DisplayName).HasMaxLength(64);
            e.Property(a => a.AvatarUrl).HasMaxLength(512);
            e.HasIndex(a => a.DisplayName);
            e.Property(a => a.BanReason).HasMaxLength(500);
            e.Property(a => a.MuteReason).HasMaxLength(500);
            e.HasIndex(a => a.Role);
        });

        model.Entity<AuditEntry>(e =>
        {
            e.Property(x => x.Action).HasMaxLength(32);
            e.Property(x => x.Target).HasMaxLength(128);
            e.Property(x => x.Details).HasColumnType("jsonb");
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.TargetAccountId);
            e.HasIndex(x => new { x.ActorId, x.At });
            e.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.TargetAccount).WithMany().HasForeignKey(x => x.TargetAccountId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<ExternalLogin>(e =>
        {
            e.Property(l => l.Provider).HasMaxLength(32);
            e.Property(l => l.ProviderUserId).HasMaxLength(128);
            e.HasIndex(l => new { l.Provider, l.ProviderUserId }).IsUnique();
            e.HasOne(l => l.Account).WithMany(a => a.Logins).HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PasswordCredential>(e =>
        {
            e.HasKey(c => c.AccountId);
            e.Property(c => c.UserName).HasMaxLength(32);
            e.Property(c => c.PasswordHash).HasMaxLength(256);
            e.HasIndex(c => c.UserName).IsUnique();
            e.HasOne(c => c.Account).WithOne().HasForeignKey<PasswordCredential>(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RefreshToken>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Channel>(e =>
        {
            e.Property(c => c.Id).HasMaxLength(32);
            e.Property(c => c.Name).HasMaxLength(64);
            e.Property(c => c.Description).HasMaxLength(256);
            e.HasData(
                new Channel { Id = "general", Name = "General", Description = "Any game, any time", SortOrder = 0 },
                new Channel { Id = "pokemon-gen1", Name = "Pokémon Gen 1", Description = "Red, Blue, Green and Yellow", SortOrder = 1 },
                new Channel { Id = "pokemon-gen2", Name = "Pokémon Gen 2", Description = "Gold, Silver and Crystal", SortOrder = 2 },
                new Channel { Id = "pokemon-gen3", Name = "Pokémon Gen 3", Description = "Emerald (English)", SortOrder = 3 },
                new Channel { Id = "tetris", Name = "Tetris", Description = "Head-to-head Tetris", SortOrder = 4 });
        });

        model.Entity<Friendship>(e =>
        {
            e.HasIndex(f => new { f.RequesterId, f.AddresseeId }).IsUnique();
            e.HasIndex(f => f.AddresseeId);
            e.HasOne(f => f.Requester).WithMany().HasForeignKey(f => f.RequesterId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(f => f.Addressee).WithMany().HasForeignKey(f => f.AddresseeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Match>(e =>
        {
            e.Property(m => m.HostGameTitle).HasMaxLength(64);
            e.Property(m => m.GuestGameTitle).HasMaxLength(64);
            e.Property(m => m.HostRomSha1).HasMaxLength(40);
            e.Property(m => m.GuestRomSha1).HasMaxLength(40);
            e.Property(m => m.Lobby).HasMaxLength(48);
            e.Property(m => m.GameKey).HasMaxLength(32);
            e.HasIndex(m => new { m.GameKey, m.DecidedAt });
            e.HasIndex(m => new { m.HostId, m.StartedAt });
            e.HasIndex(m => new { m.GuestId, m.StartedAt });
            e.HasOne(m => m.Host).WithMany().HasForeignKey(m => m.HostId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.Guest).WithMany().HasForeignKey(m => m.GuestId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PlayerGameRecord>(e =>
        {
            e.HasKey(r => new { r.AccountId, r.GameKey });
            e.Property(r => r.GameKey).HasMaxLength(32);
            e.HasIndex(r => new { r.GameKey, r.Wins });
            e.Ignore(r => r.Matches);
            e.HasOne(r => r.Account).WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<MatchResult>(e =>
        {
            e.HasIndex(r => new { r.MatchId, r.Sequence }).IsUnique();
            e.Property(r => r.HostPayload).HasColumnType("jsonb");
            e.Property(r => r.GuestPayload).HasColumnType("jsonb");
            e.Ignore(r => r.Verified);
            e.Ignore(r => r.Payload);
            e.HasOne<Match>().WithMany(m => m.Results).HasForeignKey(r => r.MatchId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
