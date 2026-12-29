namespace BlazorShop.Web.Shared.Services
{
    using System.Net.Http.Headers;
    using System.Text.Json.Serialization;

    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Services.Contracts;

    using Microsoft.AspNetCore.Components.Forms;

    public class FileUploadService : IFileUploadService
    {
        private const string UploadFailedMessage = "We couldn't upload the image. Try again.";

        private readonly IHttpClientHelper _httpClientHelper;
        private readonly IApiCallHelper _apiCallHelper;

        public FileUploadService(IHttpClientHelper httpClientHelper, IApiCallHelper apiCallHelper)
        {
            _httpClientHelper = httpClientHelper;
            _apiCallHelper = apiCallHelper;
        }

        public async Task<FileUploadResponse> UploadFileAsync(IBrowserFile file)
        {
            if (file.Size > Constant.File.MaxUploadBytes)
            {
                return new FileUploadResponse(false, $"This image is too large. Max {Constant.File.MaxUploadBytes / (1024 * 1024)} MB.");
            }

            var privateClient = await _httpClientHelper.GetPrivateClientAsync();

            using var content = new MultipartFormDataContent();
            using var fileStream = file.OpenReadStream(Constant.File.MaxUploadBytes);
            var streamContent = new StreamContent(fileStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);

            content.Add(streamContent, "file", file.Name);

            var apiCall = new ApiCall
            {
                Route = Constant.File.Upload,
                Type = Constant.ApiCallType.Post,
                Client = privateClient,
                Id = null!,
                Model = content
            };

            var result = await _apiCallHelper.ApiCallTypeCall<MultipartFormDataContent>(apiCall);

            var response = await _apiCallHelper.GetQueryResult<FileUploadResponse>(result, UploadFailedMessage);
            return response is { Success: true, Data: not null }
                ? response.Data
                : new FileUploadResponse(false, response.Message);
        }
    }
}
