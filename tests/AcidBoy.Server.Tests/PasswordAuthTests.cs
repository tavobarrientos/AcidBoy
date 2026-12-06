using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AcidBoy.Online;
using AcidBoy.Server.Admin;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AcidBoy.Server.Tests;

[Collection(ServerCollection.Name)]
public class PasswordAuthTests(ServerFixture server)
{
    private const string Password = "correct horse battery";

    private static string NewName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..20];

    private static Task<HttpResponseMessage> Register(WebApplicationFactory<Program> factory, string name, string password = Password) =>
        factory.CreateClient().PostAsJsonAsync("/auth/password/register", new PasswordSignInRequest(name, password));

    private static Task<HttpResponseMessage> Login(WebApplicationFactory<Program> factory, string name, string password = Password) =>
        factory.CreateClient().PostAsJsonAsync("/auth/password/login", new PasswordSignInRequest(name, password));

    private static async Task<string> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Error;

    private async Task<Account> AccountAsync(Guid id)
    {
        using var scope = server.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Accounts.AsNoTracking().FirstAsync(a => a.Id == id);
    }

    [DockerFact]
    public async Task Turned_Off_By_Default()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Register(server.Factory, NewName("off"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Login(server.Factory, NewName("off"))).StatusCode);
        var info = await server.Factory.CreateClient().GetFromJsonAsync<ServerInfoDto>(SelfHosting.InfoPath);
        Assert.False(info!.PasswordSignIn);
        var providers = await server.Factory.CreateClient().GetFromJsonAsync<List<ProviderDto>>("/auth/providers");
        Assert.DoesNotContain(providers!, p => p.Id == AuthProviders.Password);
    }

    [DockerFact]
    public async Task Players_Register_And_Sign_In()
    {
        var info = await server.PasswordServer.CreateClient().GetFromJsonAsync<ServerInfoDto>(SelfHosting.InfoPath);
        Assert.True(info!.PasswordSignIn);
        Assert.True(info.PasswordRegistration);
        var providers = await server.PasswordServer.CreateClient().GetFromJsonAsync<List<ProviderDto>>("/auth/providers");
        Assert.Contains(providers!, p => p.Id == AuthProviders.Password);

        string name = NewName("Ana");
        var registered = await Register(server.PasswordServer, name);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        var tokens = (await registered.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(name, tokens.Account.DisplayName); // keeps the capital letter

        // Usernames are case-insensitive; the tokens work like any other sign-in.
        var login = await Login(server.PasswordServer, name.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var again = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(tokens.Account.Id, again.Account.Id);

        using var http = server.PasswordServer.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", again.AccessToken);
        Assert.Equal(tokens.Account.Id, (await http.GetFromJsonAsync<AccountDto>("/me"))!.Id);
    }

    [DockerFact]
    public async Task Bad_Names_Passwords_And_Duplicates_Are_Refused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(server.PasswordServer, "ab")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(server.PasswordServer, "has space")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register(server.PasswordServer, NewName("short"), "1234567")).StatusCode);

        string name = NewName("dup");
        Assert.Equal(HttpStatusCode.OK, (await Register(server.PasswordServer, name)).StatusCode);
        var duplicate = await Register(server.PasswordServer, name.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("That username is taken.", await ErrorOf(duplicate));
    }

    [DockerFact]
    public async Task Wrong_Passwords_Lock_The_Account_For_A_While()
    {
        string name = NewName("lock");
        Assert.Equal(HttpStatusCode.OK, (await Register(server.PasswordServer, name)).StatusCode);

        var unknown = await Login(server.PasswordServer, NewName("nobody"));
        var wrong = await Login(server.PasswordServer, name, "wrong password");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(await ErrorOf(unknown), await ErrorOf(wrong)); // doesn't say which names exist

        for (int i = 1; i < new PasswordOptions().MaxFailedAttempts; i++)
            await Login(server.PasswordServer, name, "wrong password");
        var locked = await Login(server.PasswordServer, name); // even the right password waits
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.StartsWith("Too many wrong passwords", await ErrorOf(locked));
    }

    [DockerFact]
    public async Task Players_Change_Their_Password()
    {
        string name = NewName("change");
        var tokens = (await (await Register(server.PasswordServer, name)).Content.ReadFromJsonAsync<TokenResponse>())!;
        using var http = server.PasswordServer.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var refused = await http.PostAsJsonAsync("/auth/password/change", new PasswordChangeRequest("not it", "a new password"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var changed = await http.PostAsJsonAsync("/auth/password/change", new PasswordChangeRequest(Password, "a new password"));
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(server.PasswordServer, name)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(server.PasswordServer, name, "a new password")).StatusCode);
    }

    [DockerFact]
    public async Task Closed_Registration_Lets_Only_The_Bootstrap_Admin_In()
    {
        var info = await server.ClosedPasswordServer.CreateClient().GetFromJsonAsync<ServerInfoDto>(SelfHosting.InfoPath);
        Assert.True(info!.PasswordSignIn);
        Assert.False(info.PasswordRegistration);

        var refused = await Register(server.ClosedPasswordServer, NewName("guest"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var boss = await Register(server.ClosedPasswordServer, ServerFixture.BootstrapUserName);
        Assert.Equal(HttpStatusCode.OK, boss.StatusCode);
        var tokens = (await boss.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(AccountRole.Admin, (await AccountAsync(tokens.Account.Id)).Role);
    }

    // ------------------------------------------------------------------ admin dashboard

    /// <summary>Posts the login page's password form with its antiforgery token, like a browser.</summary>
    private static async Task<HttpResponseMessage> AdminSignIn(WebApplicationFactory<Program> factory, string name, string password)
    {
        var browser = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"), // the admin cookie is Secure outside Development
        });
        string page = await browser.GetStringAsync("/admin/login");
        Assert.Contains("name=\"password\"", page);
        string token = Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await browser.PostAsync("/admin/login/password", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["userName"] = name,
            ["password"] = password,
        }));
    }

    [DockerFact]
    public async Task Staff_Sign_In_To_The_Dashboard_With_A_Password()
    {
        string staff = NewName("mod"), player = NewName("plain");
        var staffTokens = (await (await Register(server.PasswordServer, staff)).Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(HttpStatusCode.OK, (await Register(server.PasswordServer, player)).StatusCode);
        using (var scope = server.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
            (await db.Accounts.FirstAsync(a => a.Id == staffTokens.Account.Id)).Role = AccountRole.Moderator;
            await db.SaveChangesAsync();
        }

        var signedIn = await AdminSignIn(server.PasswordServer, staff, Password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/admin/", signedIn.Headers.Location!.ToString());
        Assert.Contains(signedIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("acidboy.admin=", StringComparison.Ordinal));

        var notStaff = await AdminSignIn(server.PasswordServer, player, Password);
        Assert.Equal("/admin/denied", notStaff.Headers.Location!.ToString());

        var wrong = await AdminSignIn(server.PasswordServer, staff, "wrong password");
        Assert.Equal("/admin/login?error=password", wrong.Headers.Location!.ToString());
    }

    [DockerFact]
    public async Task Admins_Create_Accounts_And_Reset_Passwords()
    {
        Guid adminId;
        using (var scope = server.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
            var admin = new Account { DisplayName = NewName("admin"), Role = AccountRole.Admin };
            db.Accounts.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;
        }

        string name = NewName("made");
        AdminService.CreatedAccount created;
        using (var scope = server.ClosedPasswordServer.Services.CreateScope())
            created = await scope.ServiceProvider.GetRequiredService<AdminService>()
                .CreatePasswordAccountAsync(TestAdminHandler.Principal(adminId), name);
        Assert.Equal(name, created.UserName);
        var first = await Login(server.ClosedPasswordServer, name, created.Password);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var tokens = (await first.Content.ReadFromJsonAsync<TokenResponse>())!;

        string reset;
        using (var scope = server.ClosedPasswordServer.Services.CreateScope())
            reset = await scope.ServiceProvider.GetRequiredService<AdminService>().ResetPasswordAsync(TestAdminHandler.Principal(adminId), created.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(server.ClosedPasswordServer, name, created.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(server.ClosedPasswordServer, name, reset)).StatusCode);

        // The reset signed the player out everywhere.
        var refresh = await server.Factory.CreateClient().PostAsJsonAsync("/auth/refresh", new RefreshRequest(tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        using (var scope = server.Factory.Services.CreateScope())
        {
            var actions = await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().AuditLog
                .Where(e => e.ActorId == adminId).Select(e => e.Action).ToListAsync();
            Assert.Contains(AuditActions.PasswordCreate, actions);
            Assert.Contains(AuditActions.PasswordReset, actions);
        }
    }
}
