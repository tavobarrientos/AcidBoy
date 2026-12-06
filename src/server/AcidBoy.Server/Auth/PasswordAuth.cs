using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using AcidBoy.Online;
using AcidBoy.Server.Admin;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server.Auth;

/// <summary>The outcome of a password operation: an account, or an HTTP status with a message for the player.</summary>
public sealed record PasswordResult(Account? Account, int Status, string? Error)
{
    public bool Succeeded => Account is not null;
    public static PasswordResult Ok(Account account) => new(account, StatusCodes.Status200OK, null);
    public static PasswordResult Fail(int status, string error) => new(null, status, error);
}

/// <summary>
/// Username and password accounts kept by this server, so a self-hosted server needs no OAuth app.
/// Passwords are hashed with ASP.NET Core Identity's <see cref="PasswordHasher{TUser}"/>. Too many
/// wrong passwords lock the account for a while, and the endpoints are rate limited per address.
/// </summary>
public sealed partial class PasswordAccounts(AcidBoyDb db, IOptions<AuthOptions> auth,
    IOptions<AdminOptions> admin, TimeProvider time)
{
    /// <summary>Provider of the accounts' <see cref="ExternalLogin"/>; bootstrap Admins are "local:&lt;username&gt;".</summary>
    public const string LoginProvider = "local";
    public const int MinUserNameLength = 3;
    public const int MaxUserNameLength = 24;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const string RateLimitPolicy = "passwords";

    private static readonly PasswordHasher<PasswordCredential> Hasher = new();

    /// <summary>Hashed once so a sign-in with an unknown name takes as long as one with a wrong password.</summary>
    private static readonly Lazy<string> DummyHash = new(() =>
        Hasher.HashPassword(new PasswordCredential { UserName = "", PasswordHash = "" }, "not-a-real-password"));

    private PasswordOptions Options => auth.Value.Passwords;

    [GeneratedRegex("^[a-z0-9_.-]+$")]
    private static partial Regex UserNamePattern();

    /// <summary>Checks a username; returns an error for the player, or null and the lowercase form.</summary>
    public static string? ValidateUserName(string? userName, out string normalized)
    {
        normalized = (userName ?? "").Trim().ToLowerInvariant();
        if (normalized.Length < MinUserNameLength || normalized.Length > MaxUserNameLength)
            return $"The username must be {MinUserNameLength}-{MaxUserNameLength} characters.";
        if (!UserNamePattern().IsMatch(normalized))
            return "The username may only use letters, digits, '.', '-' and '_'.";
        return null;
    }

    public static string? ValidatePassword(string? password)
    {
        if (password is null || password.Length < MinPasswordLength) return $"The password must be at least {MinPasswordLength} characters.";
        if (password.Length > MaxPasswordLength) return $"The password must be at most {MaxPasswordLength} characters.";
        return null;
    }

    /// <summary>A random password for accounts staff create or reset; the player can change it.</summary>
    public static string TemporaryPassword() =>
        RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 14);

    /// <summary>Whether the username is a bootstrap Admin ("local:&lt;name&gt;" in Admin:Bootstrap).</summary>
    private bool IsBootstrap(string normalized) =>
        admin.Value.Bootstrap.Contains($"{LoginProvider}:{normalized}", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Creates an account. Players can only when registration is open, except for bootstrap Admin
    /// names, so the owner of a closed server can create the first Admin.
    /// </summary>
    public async Task<PasswordResult> RegisterAsync(string? userName, string? password, bool byStaff, CancellationToken ct = default)
    {
        if (ValidateUserName(userName, out string name) is { } nameError) return PasswordResult.Fail(StatusCodes.Status400BadRequest, nameError);
        if (ValidatePassword(password) is { } passwordError) return PasswordResult.Fail(StatusCodes.Status400BadRequest, passwordError);
        if (!byStaff && !Options.RegistrationOpen && !IsBootstrap(name))
            return PasswordResult.Fail(StatusCodes.Status403Forbidden, "This server does not let players create accounts. Ask its staff for one.");
        if (await db.PasswordCredentials.AnyAsync(c => c.UserName == name, ct)
            || await db.ExternalLogins.AnyAsync(l => l.Provider == LoginProvider && l.ProviderUserId == name, ct))
            return Taken();

        var account = new Account { DisplayName = AccountService.CleanName(userName!.Trim()) };
        account.Logins.Add(new ExternalLogin { Provider = LoginProvider, ProviderUserId = name });
        var credential = new PasswordCredential { Account = account, UserName = name, PasswordHash = "", ChangedAt = time.GetUtcNow() };
        credential.PasswordHash = Hasher.HashPassword(credential, password!);
        db.Accounts.Add(account);
        db.PasswordCredentials.Add(credential);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) // created at the same moment by another request
        {
            db.ChangeTracker.Clear();
            return Taken();
        }
        await AdminSetup.PromoteBootstrapAsync(db, admin.Value, account, time.GetUtcNow(), ct);
        return PasswordResult.Ok(account);

        static PasswordResult Taken() => PasswordResult.Fail(StatusCodes.Status409Conflict, "That username is taken.");
    }

    /// <summary>Checks a username and password, counting wrong passwords towards a lockout.</summary>
    public async Task<PasswordResult> VerifyAsync(string? userName, string? password, CancellationToken ct = default)
    {
        const string wrong = "Wrong username or password.";
        ValidateUserName(userName, out string name);
        var credential = await db.PasswordCredentials.Include(c => c.Account).FirstOrDefaultAsync(c => c.UserName == name, ct);
        if (credential?.Account is null || string.IsNullOrEmpty(password))
        {
            Hasher.VerifyHashedPassword(new PasswordCredential { UserName = "", PasswordHash = "" }, DummyHash.Value, password ?? "");
            return PasswordResult.Fail(StatusCodes.Status401Unauthorized, wrong);
        }

        var now = time.GetUtcNow();
        if (credential.LockedUntil is { } until && until > now)
        {
            int minutes = Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes));
            return PasswordResult.Fail(StatusCodes.Status429TooManyRequests,
                $"Too many wrong passwords. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}.");
        }

        var result = Hasher.VerifyHashedPassword(credential, credential.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            credential.FailedAttempts++;
            if (credential.FailedAttempts >= Math.Max(1, Options.MaxFailedAttempts))
            {
                credential.FailedAttempts = 0;
                credential.LockedUntil = now + Options.LockoutDuration;
            }
            await db.SaveChangesAsync(ct);
            return PasswordResult.Fail(StatusCodes.Status401Unauthorized, wrong);
        }

        credential.FailedAttempts = 0;
        credential.LockedUntil = null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            credential.PasswordHash = Hasher.HashPassword(credential, password);
        await db.SaveChangesAsync(ct);
        await AdminSetup.PromoteBootstrapAsync(db, admin.Value, credential.Account, now, ct);
        return PasswordResult.Ok(credential.Account);
    }

    /// <summary>Changes a signed-in player's password after checking the current one.</summary>
    public async Task<PasswordResult> ChangeAsync(Guid accountId, string? current, string? replacement, CancellationToken ct = default)
    {
        var credential = await db.PasswordCredentials.Include(c => c.Account).FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        if (credential is null) return PasswordResult.Fail(StatusCodes.Status400BadRequest, "This account has no password.");
        var check = await VerifyAsync(credential.UserName, current, ct);
        if (!check.Succeeded) return check.Status == StatusCodes.Status401Unauthorized
            ? PasswordResult.Fail(StatusCodes.Status400BadRequest, "The current password is wrong.")
            : check;
        if (ValidatePassword(replacement) is { } error) return PasswordResult.Fail(StatusCodes.Status400BadRequest, error);
        await SetPasswordAsync(credential, replacement!, ct);
        return PasswordResult.Ok(credential.Account!);
    }

    /// <summary>Replaces an account's password (staff reset); returns null if the account has none.</summary>
    public async Task<PasswordCredential?> ResetAsync(Guid accountId, string password, CancellationToken ct = default)
    {
        var credential = await db.PasswordCredentials.FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        if (credential is not null) await SetPasswordAsync(credential, password, ct);
        return credential;
    }

    private async Task SetPasswordAsync(PasswordCredential credential, string password, CancellationToken ct)
    {
        credential.PasswordHash = Hasher.HashPassword(credential, password);
        credential.ChangedAt = time.GetUtcNow();
        credential.FailedAttempts = 0;
        credential.LockedUntil = null;
        await db.SaveChangesAsync(ct);
    }

    public static void AddPasswordAccounts(WebApplicationBuilder builder, AuthOptions startup)
    {
        builder.Services.AddScoped<PasswordAccounts>();
        int perMinute = Math.Max(1, startup.Passwords.RequestsPerMinute);
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
    }

    /// <summary>
    /// <c>/auth/password/register</c>, <c>/login</c> (both return tokens like the other sign-ins) and
    /// <c>/change</c>. They answer 404 while passwords are disabled.
    /// </summary>
    public static void MapPasswordEndpoints(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth/password").RequireRateLimiting(RateLimitPolicy);

        group.MapPost("/register", async (PasswordSignInRequest request, IOptions<AuthOptions> options, PasswordAccounts passwords,
            TokenService tokens, CancellationToken ct) =>
        {
            if (!options.Value.Passwords.Enabled) return Results.NotFound();
            return await IssueAsync(await passwords.RegisterAsync(request.UserName, request.Password, byStaff: false, ct), tokens, ct);
        });

        group.MapPost("/login", async (PasswordSignInRequest request, IOptions<AuthOptions> options, PasswordAccounts passwords,
            TokenService tokens, CancellationToken ct) =>
        {
            if (!options.Value.Passwords.Enabled) return Results.NotFound();
            return await IssueAsync(await passwords.VerifyAsync(request.UserName, request.Password, ct), tokens, ct);
        });

        group.MapPost("/change", async (PasswordChangeRequest request, HttpContext context, IOptions<AuthOptions> options,
            PasswordAccounts passwords, CancellationToken ct) =>
        {
            if (!options.Value.Passwords.Enabled) return Results.NotFound();
            var result = await passwords.ChangeAsync(context.User.AccountId(), request.CurrentPassword, request.NewPassword, ct);
            return result.Succeeded ? Results.NoContent() : Error(result);
        }).RequireAuthorization();
    }

    private static async Task<IResult> IssueAsync(PasswordResult result, TokenService tokens, CancellationToken ct)
    {
        if (!result.Succeeded) return Error(result);
        try
        {
            return Results.Ok(await tokens.IssueAsync(result.Account!, ct));
        }
        catch (AccountBannedException banned)
        {
            return banned.ToResult();
        }
    }

    private static IResult Error(PasswordResult result) => Results.Json(new ErrorResponse(result.Error ?? "Failed"), statusCode: result.Status);
}
