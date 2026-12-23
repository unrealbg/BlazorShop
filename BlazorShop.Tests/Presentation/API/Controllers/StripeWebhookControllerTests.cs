namespace BlazorShop.Tests.Presentation.API.Controllers
{
    using System.Text;

    using BlazorShop.API.Controllers;
    using BlazorShop.Infrastructure.Services;

    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.Mvc;
    using Microsoft.AspNetCore.Mvc.Infrastructure;

    using Moq;

    using Xunit;

    public sealed class StripeWebhookControllerTests
    {
        private const string Signature = "t=1,v1=signature";

        private readonly Mock<IStripeWebhookService> _service = new(MockBehavior.Strict);

        [Fact]
        public async Task PayloadOfExactly1MiB_IsHandedToTheWebhookService()
        {
            var payload = new string('a', StripeWebhookController.MaxPayloadBytes);
            _service.Setup(service => service.HandleAsync(payload, Signature, It.IsAny<CancellationToken>()))
                .ReturnsAsync(StripeWebhookHandlingResult.Processed);

            var result = await CreateController(Encoding.UTF8.GetBytes(payload)).Handle(CancellationToken.None);

            Assert.IsType<OkResult>(result);
            _service.Verify(service => service.HandleAsync(payload, Signature, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task PayloadOver1MiB_Returns413_WithoutCallingTheWebhookService()
        {
            var body = new CountingStream(new byte[StripeWebhookController.MaxPayloadBytes + 1000]);

            var result = await CreateController(body, contentLength: null).Handle(CancellationToken.None);

            Assert.Equal(StatusCodes.Status413PayloadTooLarge, Assert.IsType<StatusCodeResult>(result).StatusCode);
            // Reading stops one byte past the limit instead of draining the request.
            Assert.Equal(StripeWebhookController.MaxPayloadBytes + 1, body.BytesRead);
            _service.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task DeclaredContentLengthOver1MiB_Returns413_WithoutReadingTheBody()
        {
            var body = new CountingStream(new byte[16]);

            var result = await CreateController(body, contentLength: StripeWebhookController.MaxPayloadBytes + 1L)
                .Handle(CancellationToken.None);

            Assert.Equal(StatusCodes.Status413PayloadTooLarge, Assert.IsType<StatusCodeResult>(result).StatusCode);
            Assert.Equal(0, body.BytesRead);
            _service.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(StripeWebhookHandlingResult.Processed, StatusCodes.Status200OK)]
        [InlineData(StripeWebhookHandlingResult.Duplicate, StatusCodes.Status200OK)]
        [InlineData(StripeWebhookHandlingResult.Rejected, StatusCodes.Status200OK)]
        [InlineData(StripeWebhookHandlingResult.RequiresAttention, StatusCodes.Status200OK)]
        [InlineData(StripeWebhookHandlingResult.Ignored, StatusCodes.Status200OK)]
        [InlineData(StripeWebhookHandlingResult.TransientFailure, StatusCodes.Status500InternalServerError)]
        [InlineData(StripeWebhookHandlingResult.InvalidSignature, StatusCodes.Status400BadRequest)]
        public async Task HandlingResults_MapToTheStripeAcknowledgementContract(
            StripeWebhookHandlingResult handlingResult,
            int expectedStatus)
        {
            _service.Setup(service => service.HandleAsync("{}", Signature, It.IsAny<CancellationToken>()))
                .ReturnsAsync(handlingResult);

            var result = await CreateController(Encoding.UTF8.GetBytes("{}")).Handle(CancellationToken.None);

            Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);
        }

        private StripeWebhookController CreateController(byte[] body) =>
            CreateController(new CountingStream(body), body.Length);

        private StripeWebhookController CreateController(Stream body, long? contentLength)
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Body = body;
            httpContext.Request.ContentLength = contentLength;
            httpContext.Request.Headers["Stripe-Signature"] = Signature;
            return new StripeWebhookController(_service.Object)
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext },
            };
        }

        private sealed class CountingStream(byte[] content) : MemoryStream(content)
        {
            public long BytesRead { get; private set; }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var read = await base.ReadAsync(buffer, cancellationToken);
                BytesRead += read;
                return read;
            }
        }
    }
}
