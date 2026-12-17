namespace BlazorShop.Tests.Infrastructure.Authentication
{
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Services.Contracts.Demo;
    using BlazorShop.Application.Validations.Authentication;
    using BlazorShop.Domain.Entities.Identity;
    using BlazorShop.Infrastructure.Authentication;

    using Microsoft.AspNetCore.DataProtection;

    using Xunit;

    public sealed class PasswordChangeTicketServiceTests
    {
        private readonly EphemeralDataProtectionProvider _keys = new();

        [Fact]
        public void Ticket_RoundTripsUserStampAndScope_AndIsBoundToTheCurrentStamp()
        {
            var user = User();
            var service = Service();

            var ticket = service.Read(service.Issue(user));

            Assert.NotNull(ticket);
            Assert.Equal(user.Id, ticket.UserId);
            Assert.Equal(SecurityStampHash.Compute(user.SecurityStamp), ticket.SecurityStampHash);
            Assert.Equal(string.Empty, ticket.DemoScope);
            Assert.True(service.IsBoundTo(ticket, user));
        }

        [Fact]
        public void Ticket_IsSingleUse_BecauseTheStampRotatesWithThePassword()
        {
            var user = User();
            var service = Service();
            var ticket = service.Read(service.Issue(user))!;

            user.SecurityStamp = Guid.NewGuid().ToString("N");

            Assert.False(service.IsBoundTo(ticket, user));
            Assert.False(service.IsBoundTo(ticket, User()));
        }

        [Theory]
        [InlineData("tampered")]
        [InlineData("truncated")]
        [InlineData("garbage")]
        [InlineData("empty")]
        [InlineData("other-purpose")]
        [InlineData("other-key-ring")]
        public void Read_RejectsForgedOrDamagedTickets(string variant)
        {
            var service = Service();
            var issued = service.Issue(User());
            var ticket = variant switch
            {
                "tampered" => issued[..^2] + (issued[^2] == 'A' ? 'B' : 'A') + issued[^1],
                "truncated" => issued[..(issued.Length / 2)],
                "garbage" => "not-a-ticket",
                "empty" => " ",
                "other-purpose" => _keys.CreateProtector("Another.Purpose").ToTimeLimitedDataProtector()
                    .Protect("{\"u\":\"user-1\",\"s\":\"x\",\"d\":\"\"}", DateTimeOffset.UtcNow.AddMinutes(5)),
                _ => new PasswordChangeTicketService(new EphemeralDataProtectionProvider(), new Demo(), TimeProvider.System).Issue(User()),
            };

            Assert.Null(service.Read(ticket));
        }

        [Fact]
        public void Read_RejectsExpiredTickets()
        {
            var issuedLongAgo = Service(new FixedTime(DateTimeOffset.UtcNow - PasswordChangeTicketService.Lifetime - TimeSpan.FromSeconds(1)));

            Assert.Null(Service().Read(issuedLongAgo.Issue(User())));
        }

        [Theory]
        [InlineData(null, "demo-session")]
        [InlineData("demo-session", null)]
        [InlineData("demo-session", "other-session")]
        public void Read_RejectsTicketsFromAnotherDemoScope(string? issuedIn, string? readIn)
        {
            var ticket = Service(demo: new Demo(issuedIn)).Issue(User());

            Assert.Null(Service(demo: new Demo(readIn)).Read(ticket));
            Assert.NotNull(Service(demo: new Demo(issuedIn)).Read(ticket));
        }

        [Theory]
        [InlineData("ticket", "Current123!", "Changed123!", "Changed123!", true)]
        [InlineData("", "Current123!", "Changed123!", "Changed123!", false)]
        [InlineData("ticket", "", "Changed123!", "Changed123!", false)]
        [InlineData("ticket", "Current123!", "short", "short", false)]
        [InlineData("ticket", "Current123!", "Changed123!", "Different123!", false)]
        public void Validator_ReusesPasswordChangeRulesAndRequiresATicket(string ticket, string current, string next, string confirm, bool valid)
        {
            var result = new CompleteRequiredPasswordChangeValidator().Validate(new CompleteRequiredPasswordChange
            {
                Ticket = ticket,
                CurrentPassword = current,
                NewPassword = next,
                ConfirmPassword = confirm,
            });

            Assert.Equal(valid, result.IsValid);
        }

        private PasswordChangeTicketService Service(TimeProvider? time = null, IDemoRequestContext? demo = null) =>
            new(_keys, demo ?? new Demo(), time ?? TimeProvider.System);

        private static AppUser User() => new() { Id = "user-1", SecurityStamp = Guid.NewGuid().ToString("N") };

        private sealed class Demo(string? sessionId = null) : IDemoRequestContext
        {
            public bool IsDemo => sessionId is not null;

            public string? SessionId => sessionId;

            public void EndAfterRequest()
            {
            }
        }

        private sealed class FixedTime(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }
    }
}
