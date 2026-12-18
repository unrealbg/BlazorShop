namespace BlazorShop.Tests.Application.Validations
{
    using BlazorShop.Application.DTOs.UserIdentity;
    using BlazorShop.Application.Validations.Authentication;

    using Xunit;

    public sealed class EmailChangeValidatorTests
    {
        [Theory]
        [InlineData("new@example.com", "secret", true)]
        [InlineData("  new@example.com  ", "secret", true)]
        [InlineData("", "secret", false)]
        [InlineData("   ", "secret", false)]
        [InlineData("not-an-email", "secret", false)]
        [InlineData("new@example.com", "", false)]
        public void RequestEmailChange_RequiresAValidTrimmedEmailAndThePassword(string email, string password, bool valid)
        {
            var result = new RequestEmailChangeValidator().Validate(new RequestEmailChange { NewEmail = email, CurrentPassword = password });

            Assert.Equal(valid, result.IsValid);
        }

        [Fact]
        public void RequestEmailChange_RejectsAnEmailLongerThanIdentityStores()
        {
            var email = new string('a', 250) + "@x.test";

            Assert.False(new RequestEmailChangeValidator().Validate(new RequestEmailChange { NewEmail = email, CurrentPassword = "secret" }).IsValid);
        }

        [Theory]
        [InlineData("user-1", "new@example.com", "token", true)]
        [InlineData("", "new@example.com", "token", false)]
        [InlineData("user-1", "", "token", false)]
        [InlineData("user-1", "not-an-email", "token", false)]
        [InlineData("user-1", "new@example.com", "", false)]
        public void ConfirmEmailChange_RequiresAllThreeValues(string userId, string email, string token, bool valid)
        {
            var result = new ConfirmEmailChangeValidator().Validate(new ConfirmEmailChange { UserId = userId, NewEmail = email, Token = token });

            Assert.Equal(valid, result.IsValid);
        }
    }
}
