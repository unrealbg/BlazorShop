namespace BlazorShop.Storefront.Services
{
    using System.Globalization;

    public static class StorefrontFormat
    {
        public static string Price(decimal amount)
        {
            return $"€ {amount.ToString("0.00", CultureInfo.InvariantCulture)}";
        }

        public static string Truncate(string? value, int maxLength)
        {
            var text = value?.Trim() ?? string.Empty;
            if (text.Length <= maxLength)
            {
                return text;
            }

            // Cut at the last space that fits; a single longer word is cut at the limit.
            var space = text.LastIndexOf(' ', maxLength);
            return $"{text[..(space > 0 ? space : maxLength)].TrimEnd(' ', ',', ';', ':', '.', '-', '–', '—')}…";
        }
    }
}
