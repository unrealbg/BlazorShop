namespace BlazorShop.Tests.Presentation.API
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Text.RegularExpressions;

    using BlazorShop.API.Controllers;
    using BlazorShop.API.Options;
    using BlazorShop.API.RateLimiting;
    using BlazorShop.Application.DTOs;

    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Hosting.Server;
    using Microsoft.AspNetCore.Hosting.Server.Features;
    using Microsoft.AspNetCore.Http.Metadata;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;

    using Xunit;

    public class UploadSizeLimitTests
    {
        [Fact]
        public void BrowserProxyAndApi_ShareOneLimit()
        {
            Assert.Equal(5 * 1024 * 1024, FileUploadController.MaxFileSizeBytes);
            Assert.Equal(FileUploadController.MaxFileSizeBytes, BlazorShop.Web.Shared.Constant.File.MaxUploadBytes);

            var limit = typeof(FileUploadController).GetMethod(nameof(FileUploadController.UploadFile))!
                .GetCustomAttributes(typeof(RequestSizeLimitAttribute), false).Cast<IRequestSizeLimitMetadata>().Single();
            Assert.Equal(6 * 1024 * 1024, limit.MaxRequestBodySize);

            var nginx = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "BlazorShop.Presentation", "BlazorShop.Web", "nginx.conf")).ReplaceLineEndings("\n");
            Assert.Equal("client_max_body_size 6m;", Assert.Single(Regex.Matches(nginx, "client_max_body_size[^;]*;")).Value);

            // Apart from the size, the upload is proxied exactly like the rest of the API.
            var upload = Location(nginx, "location = /api/upload/image {");
            Assert.Contains("client_max_body_size 6m;", upload);
            Assert.Equal(
                Location(nginx, "location /api/ {").Select(line => line.Replace("/api/;", "/api/upload/image;", StringComparison.Ordinal)),
                upload.Where(line => !line.StartsWith("client_max_body_size", StringComparison.Ordinal)));
        }

        // Kestrel enforces RequestSizeLimit and the in-memory test server does not, so this one listens on a real port.
        [Theory]
        [InlineData(FileUploadController.MaxFileSizeBytes, HttpStatusCode.OK)]
        [InlineData(FileUploadController.MaxFileSizeBytes + 1, HttpStatusCode.BadRequest)]
        [InlineData(FileUploadController.MaxRequestSizeBytes, null)]
        public async Task Kestrel_AcceptsAMaximumSizeFileInItsMultipartEnvelope(long size, HttpStatusCode? expected)
        {
            var contentRoot = Directory.CreateTempSubdirectory("blazorshop-upload-limit-").FullName;
            try
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = contentRoot });
                builder.WebHost.UseUrls("http://127.0.0.1:0");
                builder.Logging.ClearProviders();
                builder.Services.Configure<ApiRuntimeOptions>(options => options.RateLimiting.Enabled = false);
                builder.Services.AddUserRateLimiting();
                builder.Services.AddControllers().AddApplicationPart(typeof(FileUploadController).Assembly);
                await using var app = builder.Build();
                app.MapControllers().AllowAnonymous();
                await app.StartAsync();

                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
                using var client = new HttpClient { BaseAddress = new Uri(address) };
                var bytes = new byte[size];
                new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
                using var form = new MultipartFormDataContent();
                var image = new ByteArrayContent(bytes);
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(image, "file", "limit.png");
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/upload/image") { Content = form };
                request.Headers.ExpectContinue = true;

                using var response = await client.SendAsync(request);

                if (expected is { } status)
                {
                    Assert.Equal(status, response.StatusCode);
                    var body = await response.Content.ReadFromJsonAsync<FileUploadResponse>();
                    Assert.Equal(status == HttpStatusCode.OK, body!.Success);
                    if (!body.Success) Assert.Equal("File too large. Max 5 MB.", body.Message);
                }
                else
                {
                    Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, response.StatusCode.ToString());
                }

                Assert.Equal(expected == HttpStatusCode.OK ? 1 : 0, Directory.GetFiles(contentRoot, "*.png", SearchOption.AllDirectories).Length);
            }
            finally
            {
                Directory.Delete(contentRoot, recursive: true);
            }
        }

        private static string[] Location(string nginx, string opening)
        {
            var start = nginx.IndexOf(opening, StringComparison.Ordinal) + opening.Length;
            Assert.True(start >= opening.Length, $"{opening} is missing.");
            return nginx[start..nginx.IndexOf('}', start)].Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BlazorShop.sln"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
        }
    }
}
