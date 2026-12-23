namespace BlazorShop.Application.Validations.Authentication
{
    using BlazorShop.Application.DTOs.UserIdentity;

    using FluentValidation;

    public class RequestEmailChangeValidator : AbstractValidator<RequestEmailChange>
    {
        // Identity's user name and email columns are 256 characters.
        public const int MaxEmailLength = 256;

        public RequestEmailChangeValidator()
        {
            RuleFor(x => x.NewEmail)
                .Must(email => !string.IsNullOrWhiteSpace(email)).WithMessage("A new email address is required.")
                .Must(email => email is null || email.Trim().Length <= MaxEmailLength).WithMessage("The email address is too long.")
                .Must(email => string.IsNullOrWhiteSpace(email) || IsEmail(email.Trim())).WithMessage("Enter a valid email address.");
            RuleFor(x => x.CurrentPassword).NotEmpty().WithMessage("Your current password is required.");
        }

        internal static bool IsEmail(string value) =>
            new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(value);
    }

    public class ConfirmEmailChangeValidator : AbstractValidator<ConfirmEmailChange>
    {
        public ConfirmEmailChangeValidator()
        {
            RuleFor(x => x.UserId).NotEmpty();
            RuleFor(x => x.Token).NotEmpty();
            RuleFor(x => x.NewEmail)
                .Must(email => !string.IsNullOrWhiteSpace(email)
                    && email.Trim().Length <= RequestEmailChangeValidator.MaxEmailLength
                    && RequestEmailChangeValidator.IsEmail(email.Trim()));
        }
    }
}
