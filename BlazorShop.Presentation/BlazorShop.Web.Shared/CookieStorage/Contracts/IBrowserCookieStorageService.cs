namespace BlazorShop.Web.Shared.CookieStorage.Contracts
{
    public interface IBrowserCookieStorageService
    {
        Task SetAsync(string name, string value, int days, string path = "/");

        Task SetAsync(string name, string value, TimeSpan lifetime);

        Task<string?> GetAsync(string name);

        Task RemoveAsync(string name);
    }
}