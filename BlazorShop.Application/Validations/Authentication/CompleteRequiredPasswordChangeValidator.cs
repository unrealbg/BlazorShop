namespace BlazorShop.Application.Validations.Authentication
{
    using BlazorShop.Application.DTOs.UserIdentity;

    using FluentValidation;

    public class CompleteRequiredPasswordChangeValidator : AbstractValidator<CompleteRequiredPasswordChange>
    {
        public CompleteRequiredPasswordChangeValidator()
        {
            // The same password rules as an ordinary password change.
            Include(new ChangePasswordValidator());
            RuleFor(x => x.Ticket).NotEmpty();
        }
    }
}
