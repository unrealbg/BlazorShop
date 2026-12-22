namespace BlazorShop.Application.Validations.Orders
{
    using BlazorShop.Application.DTOs.Admin.Orders;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Domain.Common;
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Entities.Payment;

    using FluentValidation;

    // Lengths are checked on the trimmed values the service persists.
    internal static class OrderRequestText
    {
        public static string Trimmed(string? value) => value?.Trim() ?? string.Empty;
    }

    public class UpdateTrackingRequestValidator : AbstractValidator<UpdateTrackingRequest>
    {
        public UpdateTrackingRequestValidator()
        {
            RuleFor(x => x.Carrier)
                .Must(value => OrderRequestText.Trimmed(value).Length <= OrderConstraints.ShippingCarrierMaxLength)
                .WithMessage($"Carrier must be {OrderConstraints.ShippingCarrierMaxLength} characters or fewer.");

            RuleFor(x => x.TrackingNumber)
                .Must(value => OrderRequestText.Trimmed(value).Length <= OrderConstraints.TrackingNumberMaxLength)
                .WithMessage($"Tracking number must be {OrderConstraints.TrackingNumberMaxLength} characters or fewer.");

            RuleFor(x => x.TrackingUrl)
                .Cascade(CascadeMode.Stop)
                .Must(value => OrderRequestText.Trimmed(value).Length <= OrderConstraints.TrackingUrlMaxLength)
                .WithMessage($"Tracking URL must be {OrderConstraints.TrackingUrlMaxLength} characters or fewer.")
                .Must(value => OrderRequestText.Trimmed(value).Length == 0 || SafeHttpUrl.IsSafe(value))
                .WithMessage("Tracking URL must be an absolute http or https URL.");
        }
    }

    public class UpdateShippingStatusRequestValidator : AbstractValidator<UpdateShippingStatusRequest>
    {
        public UpdateShippingStatusRequestValidator()
        {
            RuleFor(x => x.FulfillmentStatus)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .WithMessage("Fulfillment status is invalid.")
                .MaximumLength(OrderConstraints.FulfillmentStatusMaxLength)
                .WithMessage("Fulfillment status is invalid.")
                .IsEnumName(typeof(FulfillmentStatus), caseSensitive: false)
                .WithMessage("Fulfillment status is invalid.");
        }
    }

    public class UpdateOrderAdminNoteRequestValidator : AbstractValidator<UpdateOrderAdminNoteRequest>
    {
        public UpdateOrderAdminNoteRequestValidator()
        {
            RuleFor(x => x.AdminNote)
                .Must(value => OrderRequestText.Trimmed(value).Length <= OrderConstraints.AdminNoteMaxLength)
                .WithMessage("Admin note must be 2,000 characters or fewer.");
        }
    }
}
