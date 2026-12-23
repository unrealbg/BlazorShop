namespace BlazorShop.Web.Shared.Services
{
    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Models.Admin.PaymentEvents;
    using BlazorShop.Web.Shared.Services.Contracts;

    public class AdminPaymentEventService : IAdminPaymentEventService
    {
        private readonly IHttpClientHelper _httpClientHelper;
        private readonly IApiCallHelper _apiCallHelper;

        public AdminPaymentEventService(IHttpClientHelper httpClientHelper, IApiCallHelper apiCallHelper)
        {
            _httpClientHelper = httpClientHelper;
            _apiCallHelper = apiCallHelper;
        }

        public async Task<QueryResult<PagedResult<AdminPaymentEventDto>>> GetAsync(
            string status = AdminPaymentEventStatus.Unresolved,
            int page = 1,
            int pageSize = 20)
        {
            var route = $"{Constant.AdminPaymentEvents.Base}?status={Uri.EscapeDataString(NormalizeStatus(status))}"
                + $"&page={Math.Max(1, page)}&pageSize={Math.Clamp(pageSize, 1, 100)}";
            var result = await SendAsync<Unit>(route, Constant.ApiCallType.Get);
            return await _apiCallHelper.GetQueryResult<PagedResult<AdminPaymentEventDto>>(
                result,
                "We couldn't load payment events right now. Please try again.");
        }

        public async Task<QueryResult<AdminPaymentEventCountDto>> GetCountAsync(string status = AdminPaymentEventStatus.Unresolved)
        {
            var result = await SendAsync<Unit>(
                $"{Constant.AdminPaymentEvents.Count}?status={Uri.EscapeDataString(NormalizeStatus(status))}",
                Constant.ApiCallType.Get);
            return await _apiCallHelper.GetQueryResult<AdminPaymentEventCountDto>(
                result,
                "We couldn't count payment events right now. Please try again.");
        }

        public async Task<ServiceResponse<AdminPaymentEventDto>> ResolveAsync(Guid id, ResolvePaymentEventRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            // A 400/404/409 carries the server's reason, which is returned as the message.
            var result = await SendAsync(
                $"{Constant.AdminPaymentEvents.Base}/{id}/{Constant.AdminPaymentEvents.ResolveSuffix}",
                Constant.ApiCallType.Post,
                request);
            return await _apiCallHelper.GetMutationResponse<AdminPaymentEventDto>(
                result,
                "We couldn't resolve this payment event right now. Please try again.");
        }

        private static string NormalizeStatus(string? status) =>
            string.IsNullOrWhiteSpace(status) ? AdminPaymentEventStatus.Unresolved : status.Trim().ToLowerInvariant();

        private async Task<HttpResponseMessage> SendAsync<TModel>(string route, string type, TModel? model = default)
        {
            var client = await _httpClientHelper.GetPrivateClientAsync();
            return await _apiCallHelper.ApiCallTypeCall<TModel>(new ApiCall
            {
                Client = client,
                Route = route,
                Type = type,
                Model = model,
            });
        }
    }
}
