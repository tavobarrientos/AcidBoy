using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace AcidBoy.Server.Admin.Components;

/// <summary>
/// Base for dashboard pages: the signed-in staff member, and <see cref="RunAsync"/>, which turns
/// refused actions (<see cref="AdminException"/>) into a message instead of breaking the page.
/// </summary>
public abstract class AdminPage : ComponentBase
{
    [CascadingParameter] private Task<AuthenticationState> AuthenticationState { get; set; } = null!;
    [Inject] protected AdminService Admin { get; set; } = null!;

    protected ClaimsPrincipal User { get; private set; } = new();

    /// <summary>The last result shown at the top of the page.</summary>
    protected string? Error { get; set; }
    protected string? Success { get; set; }

    /// <summary>The staff member's role, read from the database when the page opened (actions re-check it).</summary>
    protected Data.AccountRole Role { get; private set; }
    protected Guid MyId { get; private set; }
    protected bool IsAdmin => Role == Data.AccountRole.Admin;

    protected override async Task OnInitializedAsync()
    {
        User = (await AuthenticationState).User;
        await RunAsync(async () =>
        {
            var actor = await Admin.ActorAsync(User);
            Role = actor.Role;
            MyId = actor.Id;
            await LoadAsync();
        });
    }

    /// <summary>Loads the page's data (also called after each successful action).</summary>
    protected virtual Task LoadAsync() => Task.CompletedTask;

    // One database operation at a time: a page's services (and their DbContext) are shared by its
    // clicks and its refresh timer.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>For refresh timers: reloads unless an action is running, then redraws.</summary>
    protected Task RefreshAsync() => InvokeAsync(async () =>
    {
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            await LoadAsync();
        }
        catch (AdminException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            _gate.Release();
        }
        StateHasChanged();
    });

    /// <summary>Runs an action; shows <paramref name="success"/> or the reason it was refused, then reloads.</summary>
    protected async Task RunAsync(Func<Task> action, string? success = null)
    {
        await _gate.WaitAsync();
        Error = null;
        Success = null;
        try
        {
            await action();
            if (success is not null)
            {
                Success = success;
                await LoadAsync();
            }
        }
        catch (AdminException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            _gate.Release();
        }
    }
}
