namespace BlazorShop.Application.Mapping
{
    using System.Diagnostics.CodeAnalysis;

    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Domain.Entities.Payment;

    public static class PaymentMappings
    {
        [return: NotNullIfNotNull(nameof(source))]
        public static GetPaymentMethod? ToGetPaymentMethod(this PaymentMethod? source)
        {
            return source is null ? null : new GetPaymentMethod { Id = source.Id, Name = source.Name };
        }

        public static List<GetPaymentMethod> ToGetPaymentMethods(this IEnumerable<PaymentMethod>? source)
        {
            return source.MapToList(method => method.ToGetPaymentMethod());
        }
    }
}
