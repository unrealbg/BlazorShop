namespace BlazorShop.Web.Authentication.Providers;

public interface IAuthUiHintService
{
    /// <summary>
    /// Writes the storefront's account menu hint for the current session and follows later changes.
    /// </summary>
    Task StartAsync();
}
