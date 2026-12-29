namespace BlazorShop.Tests.Presentation.Services
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Text;

    using BlazorShop.Web.Shared;
    using BlazorShop.Web.Shared.Helper;
    using BlazorShop.Web.Shared.Helper.Contracts;
    using BlazorShop.Web.Shared.Models;
    using BlazorShop.Web.Shared.Services;

    using Microsoft.AspNetCore.Components.Forms;

    using Moq;

    using Xunit;

    public class FileUploadServiceTests
    {
        private const string FailedMessage = "We couldn't upload the image. Try again.";

        [Fact]
        public async Task UploadFileAsync_Success_ReturnsTheUploadedUrl()
        {
            var uploaded = new FileUploadResponse(true, "File uploaded successfully.", "/uploads/image.png");
            var file = CreateFile(Constant.File.MaxUploadBytes);

            var (result, requests) = await UploadAsync(file, new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(uploaded) });

            Assert.Equal(uploaded, result);
            Assert.Equal(1, requests);
            file.Verify(item => item.OpenReadStream(Constant.File.MaxUploadBytes, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task UploadFileAsync_FileOverTheLimit_IsRejectedWithoutARequest()
        {
            var file = CreateFile(Constant.File.MaxUploadBytes + 1);

            var (result, requests) = await UploadAsync(file, new HttpResponseMessage(HttpStatusCode.OK));

            Assert.Equal(new FileUploadResponse(false, "This image is too large. Max 5 MB."), result);
            Assert.Equal(0, requests);
            file.Verify(item => item.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, "application/json", "{\"success\":false,\"message\":\"This demo workspace has reached its image upload limit.\"}", "This demo workspace has reached its image upload limit.")]
        [InlineData(HttpStatusCode.TooManyRequests, "application/json", "{\"message\":\"Too many requests. Please try again later.\"}", "Too many requests. Please try again later.")]
        [InlineData(HttpStatusCode.RequestEntityTooLarge, "text/html", "<html><title>413 Request Entity Too Large</title></html>", FailedMessage)]
        [InlineData(HttpStatusCode.InternalServerError, "application/json", "{\"message\":\"internal detail\"}", FailedMessage)]
        public async Task UploadFileAsync_Failure_ReturnsTheApiMessageOrAFriendlyFallback(HttpStatusCode status, string mediaType, string body, string expected)
        {
            var (result, _) = await UploadAsync(CreateFile(12), new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) });

            Assert.Equal(new FileUploadResponse(false, expected), result);
        }

        private static Mock<IBrowserFile> CreateFile(long size)
        {
            var file = new Mock<IBrowserFile>();
            file.Setup(item => item.Size).Returns(size);
            file.Setup(item => item.Name).Returns("image.png");
            file.Setup(item => item.ContentType).Returns("image/png");
            file.Setup(item => item.OpenReadStream(It.IsAny<long>(), It.IsAny<CancellationToken>())).Returns(() => new MemoryStream([1, 2, 3]));
            return file;
        }

        private static async Task<(FileUploadResponse Result, int Requests)> UploadAsync(Mock<IBrowserFile> file, HttpResponseMessage response)
        {
            using var transport = new StubTransport(response);
            using var client = new HttpClient(transport) { BaseAddress = new Uri("https://api.example.test/api/") };
            var clients = new Mock<IHttpClientHelper>();
            clients.Setup(helper => helper.GetPrivateClientAsync()).ReturnsAsync(client);

            var result = await new FileUploadService(clients.Object, new ApiCallHelper()).UploadFileAsync(file.Object);
            return (result, transport.Requests);
        }

        private sealed class StubTransport(HttpResponseMessage response) : HttpMessageHandler
        {
            public int Requests { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Assert.Equal("/api/upload/image", request.RequestUri!.AbsolutePath);
                Requests++;
                return Task.FromResult(response);
            }
        }
    }
}
