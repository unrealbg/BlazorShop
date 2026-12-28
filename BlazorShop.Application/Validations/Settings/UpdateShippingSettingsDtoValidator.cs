namespace BlazorShop.Application.Validations.Settings
{
    using BlazorShop.Application.DTOs.Admin.Settings;
    using BlazorShop.Domain.Constants;

    using FluentValidation;

    public class UpdateShippingSettingsDtoValidator : AbstractValidator<UpdateShippingSettingsDto>
    {
        public UpdateShippingSettingsDtoValidator()
        {
            RuleFor(settings => settings.StandardShippingFee)
                .Cascade(CascadeMode.Stop)
                .NotNull()
                .WithMessage("Standard shipping fee is required.")
                .InclusiveBetween(0m, ShippingConstraints.StandardShippingFeeMax)
                .WithMessage("Standard shipping fee must be between 0 and 1,000.")
                .PrecisionScale(18, 2, ignoreTrailingZeros: true)
                .WithMessage("Standard shipping fee can have at most two decimal places.");

            RuleFor(settings => settings.FreeShippingThreshold)
                .Cascade(CascadeMode.Stop)
                .Must(threshold => threshold is null or (> 0m and <= ShippingConstraints.FreeShippingThresholdMax))
                .WithMessage("Free shipping threshold must be greater than 0 and at most 1,000,000, or empty to disable it.")
                .PrecisionScale(18, 2, ignoreTrailingZeros: true)
                .WithMessage("Free shipping threshold can have at most two decimal places.");
        }
    }
}
