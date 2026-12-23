namespace BlazorShop.Tests.Infrastructure.Services
{
    using BlazorShop.Application.DTOs;
    using BlazorShop.Infrastructure.Services;
    using BlazorShop.Tests.TestUtilities;

    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    using Moq;

    using Xunit;

    public class EmailServiceTests
    {
        [Fact]
        public async Task SendEmailAsync_WhenDeliveryIsDisabled_CompletesWithoutConnecting()
        {
            var service = new EmailService(
                Options.Create(new EmailSettings { Enabled = false }),
                FakeDemoRequestContext.Store,
                Mock.Of<ILogger<EmailService>>());

            await service.SendEmailAsync("customer@example.com", "Test", "Body");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task SendEmailAsync_WithDeliveryEnabled_ReachesSmtpOnlyOutsideDemo(bool demo)
        {
            await using var smtp = new LoopbackSmtpSink();
            var logger = new RecordingLogger();
            var service = new EmailService(
                Options.Create(new EmailSettings
                {
                    Enabled = true,
                    From = "store@example.test",
                    DisplayName = "Synthetic store",
                    SmtpServer = "127.0.0.1",
                    Port = smtp.Port,
                    UseSsl = false,
                }),
                demo ? FakeDemoRequestContext.Demo : FakeDemoRequestContext.Store,
                logger);

            await service.SendEmailAsync("private-recipient@example.test", "Private subject", "Private body");

            Assert.Equal(demo ? 0 : 1, smtp.Messages.Count);
            if (demo)
            {
                var entry = Assert.Single(logger.Entries);
                Assert.Contains("suppressed", entry, StringComparison.Ordinal);
                Assert.DoesNotContain("private", entry, StringComparison.OrdinalIgnoreCase);
            }
        }

        private sealed class RecordingLogger : ILogger<EmailService>
        {
            public List<string> Entries { get; } = [];

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                Entries.Add(formatter(state, exception));
        }
    }
}
