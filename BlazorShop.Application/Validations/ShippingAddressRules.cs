namespace BlazorShop.Application.Validations
{
    using FluentValidation;

    // Lengths are checked on the trimmed values that are persisted.
    internal static class ShippingAddressRules
    {
        public static IRuleBuilderOptions<T, string?> RequiredShippingText<T>(
            this IRuleBuilder<T, string?> rule, string label, int maxLength) => rule
            .Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage($"{label} is required.")
            .ShippingText(label, maxLength);

        public static IRuleBuilderOptions<T, string?> ShippingText<T>(
            this IRuleBuilder<T, string?> rule, string label, int maxLength, bool multiline = false) => rule
            .Must(value => (value?.Trim().Length ?? 0) <= maxLength)
            .WithMessage($"{label} must be {maxLength} characters or fewer.")
            // PostgreSQL rejects NUL, and control characters have no place in a printed address.
            .Must(value => value is null || !value.Trim().Any(character =>
                char.IsControl(character) && !(multiline && (character is '\r' or '\n' or '\t'))))
            .WithMessage($"{label} contains characters that are not allowed.");
    }
}
