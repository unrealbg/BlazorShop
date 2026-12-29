namespace BlazorShop.Tests.Presentation.API.Controllers
{
    using BlazorShop.API.Controllers;
    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Infrastructure.Demo;
    using BlazorShop.Tests.TestUtilities;

    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.Extensions.FileProviders;

    using Moq;

    using Xunit;

    public class FileUploadControllerTests
    {
        [Fact]
        public async Task UploadFile_WhenFileMissing_ReturnsBadRequest()
        {
            var contentRootPath = CreateTempDirectory();

            try
            {
                var controller = CreateController(contentRootPath);

                var result = await controller.UploadFile(new FileUploadController.ImageUploadForm());

                var badRequest = Assert.IsType<BadRequestObjectResult>(result);
                var response = Assert.IsType<FileUploadResponse>(badRequest.Value);
                Assert.False(response.Success);
                Assert.Equal("No file uploaded.", response.Message);
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        [Fact]
        public async Task UploadFile_WhenSignatureDoesNotMatchContentType_ReturnsBadRequest()
        {
            var contentRootPath = CreateTempDirectory();
            await using var fileStream = new MemoryStream([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]);

            try
            {
                var controller = CreateController(contentRootPath);
                var file = CreateFormFile(fileStream, "image/png", "avatar.png");

                var result = await controller.UploadFile(new FileUploadController.ImageUploadForm { File = file });

                var badRequest = Assert.IsType<BadRequestObjectResult>(result);
                var response = Assert.IsType<FileUploadResponse>(badRequest.Value);
                Assert.False(response.Success);
                Assert.Equal("Invalid image content. The uploaded file does not match its declared type.", response.Message);
                Assert.False(Directory.Exists(Path.Combine(contentRootPath, "uploads")));
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        [Fact]
        public async Task UploadFile_WhenPngIsValid_ReturnsOkAndPersistsSafeExtension()
        {
            var contentRootPath = CreateTempDirectory();
            await using var fileStream = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03, 0x04]);

            try
            {
                var controller = CreateController(contentRootPath);
                var file = CreateFormFile(fileStream, "image/png", "avatar.png");

                var result = await controller.UploadFile(new FileUploadController.ImageUploadForm { File = file });

                var ok = Assert.IsType<OkObjectResult>(result);
                var response = Assert.IsType<FileUploadResponse>(ok.Value);
                var uploadsPath = Path.Combine(contentRootPath, "uploads");
                var savedFiles = Directory.GetFiles(uploadsPath);

                Assert.True(response.Success);
                Assert.Equal("File uploaded successfully.", response.Message);
                Assert.Contains("/uploads/", response.Url, StringComparison.OrdinalIgnoreCase);
                Assert.Single(savedFiles);
                Assert.EndsWith(".png", savedFiles[0], StringComparison.OrdinalIgnoreCase);
                Assert.Contains(Path.GetFileName(savedFiles[0]), response.Url, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        [Theory]
        [InlineData(FileUploadController.MaxFileSizeBytes, true)]
        [InlineData(FileUploadController.MaxFileSizeBytes + 1, false)]
        public async Task UploadFile_AcceptsExactlyTheMaximumFileSize(long size, bool accepted)
        {
            var contentRootPath = CreateTempDirectory();
            var content = new byte[size];
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(content, 0);
            await using var fileStream = new MemoryStream(content);

            try
            {
                var result = await CreateController(contentRootPath)
                    .UploadFile(new FileUploadController.ImageUploadForm { File = CreateFormFile(fileStream, "image/png", "limit.png") });

                if (accepted)
                {
                    Assert.IsType<OkObjectResult>(result);
                    Assert.Equal(size, new FileInfo(Assert.Single(Directory.GetFiles(contentRootPath, "*", SearchOption.AllDirectories))).Length);
                }
                else
                {
                    var response = Assert.IsType<FileUploadResponse>(Assert.IsType<BadRequestObjectResult>(result).Value);
                    Assert.Equal("File too large. Max 5 MB.", response.Message);
                    Assert.Empty(Directory.GetFiles(contentRootPath, "*", SearchOption.AllDirectories));
                }
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        [Fact]
        public async Task UploadFile_InDemoOverTheQuota_IsRejectedAndWritesNothing()
        {
            var contentRootPath = CreateTempDirectory();
            await using var fileStream = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

            try
            {
                var controller = CreateController(contentRootPath, new FakeDemoRequestContext("session-1", isDemo: true), CreateQuota(allowed: false));

                var result = await controller.UploadFile(new FileUploadController.ImageUploadForm { File = CreateFormFile(fileStream, "image/png", "avatar.png") });

                var response = Assert.IsType<FileUploadResponse>(Assert.IsType<BadRequestObjectResult>(result).Value);
                Assert.Equal("This demo workspace has reached its image upload limit.", response.Message);
                Assert.Empty(Directory.GetFiles(contentRootPath, "*", SearchOption.AllDirectories));
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        [Theory]
        [InlineData("session-1")]
        [InlineData(null)]
        [InlineData(" ")]
        public async Task UploadFile_InDemo_NeverWritesToTheSharedUploadsRoot(string? sessionId)
        {
            var contentRootPath = CreateTempDirectory();
            await using var fileStream = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03, 0x04]);

            try
            {
                var controller = CreateController(contentRootPath, new FakeDemoRequestContext(sessionId, isDemo: true), CreateQuota(allowed: true));
                var file = CreateFormFile(fileStream, "image/png", "avatar.png");

                var result = await controller.UploadFile(new FileUploadController.ImageUploadForm { File = file });

                var saved = Directory.GetFiles(contentRootPath, "*", SearchOption.AllDirectories);
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    var rejected = Assert.IsType<FileUploadResponse>(Assert.IsType<BadRequestObjectResult>(result).Value);
                    Assert.False(rejected.Success);
                    Assert.Empty(saved);
                }
                else
                {
                    Assert.IsType<OkObjectResult>(result);
                    Assert.Equal(Path.Combine(contentRootPath, "uploads", "demo", sessionId), Path.GetDirectoryName(Assert.Single(saved)));
                }
            }
            finally
            {
                DeleteDirectory(contentRootPath);
            }
        }

        private static IDemoSessionManager CreateQuota(bool allowed)
        {
            var sessions = new Mock<IDemoSessionManager>();
            sessions.Setup(manager => manager.TryReserveUpload("session-1", It.IsAny<long>())).Returns(allowed);
            return sessions.Object;
        }

        private static FileUploadController CreateController(string contentRootPath, IDemoRequestContext? demoContext = null, IDemoSessionManager? sessions = null)
        {
            var controller = new FileUploadController(new TestWebHostEnvironment { ContentRootPath = contentRootPath }, demoContext, sessions)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext(),
                },
            };

            controller.HttpContext.Request.Scheme = "https";
            controller.HttpContext.Request.Host = new HostString("shop.example.com");
            return controller;
        }

        private static IFormFile CreateFormFile(Stream stream, string contentType, string fileName)
        {
            return new FormFile(stream, 0, stream.Length, "file", fileName)
            {
                Headers = new HeaderDictionary(),
                ContentType = contentType,
            };
        }

        private static string CreateTempDirectory()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void DeleteDirectory(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }

        private sealed class TestWebHostEnvironment : IWebHostEnvironment
        {
            public string EnvironmentName { get; set; } = "Tests";

            public string ApplicationName { get; set; } = nameof(FileUploadControllerTests);

            public string WebRootPath { get; set; } = string.Empty;

            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();

            public string ContentRootPath { get; set; } = string.Empty;

            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        }
    }
}