namespace BlazorShop.Web.Authentication.Providers;

using System.Security.Claims;
using BlazorShop.Web.Shared;
using BlazorShop.Web.Shared.CookieStorage.Contracts;
using Microsoft.AspNetCore.Components.Authorization;

/// <summary>
/// Keeps the storefront's account menu hint (<see cref="Constant.AuthUiHint"/>) in step with this
/// tab's session. Sign-in, restore, logout and every forced sign-out raise
/// <see cref="AuthenticationStateProvider.AuthenticationStateChanged"/>, so no page has to call it.
/// </summary>
public sealed class AuthUiHintService(
    AuthenticationStateProvider authenticationStateProvider,
    IBrowserCookieStorageService cookies,
    IAuthenticationSessionCoordinator coordinator) : IAuthUiHintService, IDisposable
{
    // The default lifetimes of the refresh cookie and of a demo session. Every page load with a session renews the hint.
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);
    private static readonly TimeSpan DemoLifetime = TimeSpan.FromMinutes(30);

    private readonly SemaphoreSlim gate = new(1, 1);

    public Task StartAsync()
    {
        authenticationStateProvider.AuthenticationStateChanged += OnAuthenticationStateChanged;
        return SyncAsync();
    }

    public void Dispose() => authenticationStateProvider.AuthenticationStateChanged -= OnAuthenticationStateChanged;

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) => _ = SyncAsync();

    // Reads the state again under the gate, so the last write always matches the latest session.
    private async Task SyncAsync()
    {
        await gate.WaitAsync();
        try
        {
            var user = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
            if (user.Identity?.IsAuthenticated == true)
            {
                await cookies.SetAsync(Constant.AuthUiHint.Name, ResolveValue(user), ResolveLifetime(user));
            }
            else if (!await IsSignedInFromAnotherTabAsync())
            {
                await cookies.RemoveAsync(Constant.AuthUiHint.Name);
            }
        }
        catch (Exception)
        {
            // The hint only changes a menu; it must never break sign-in or sign-out.
        }
        finally
        {
            gate.Release();
        }
    }

    // During a sign-in elsewhere this tab is briefly anonymous. It must not remove the other tab's hint.
    private async Task<bool> IsSignedInFromAnotherTabAsync()
    {
        try
        {
            return await coordinator.IsSignedInAsync(await coordinator.GetEpochAsync());
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static TimeSpan ResolveLifetime(ClaimsPrincipal user) =>
        user.HasClaim(claim => claim.Type == Constant.Administration.DemoSessionClaimType) ? DemoLifetime : Lifetime;

    private static string ResolveValue(ClaimsPrincipal user) =>
        user.IsInRole(Constant.Administration.AdminRole) ? Constant.AuthUiHint.Admin : Constant.AuthUiHint.Customer;
}
