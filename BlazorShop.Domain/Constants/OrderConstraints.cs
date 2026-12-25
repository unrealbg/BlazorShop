namespace BlazorShop.Domain.Constants
{
    // The shipping address limits, AdminNote and FulfillmentStatus mirror the EF column lengths. The tracking columns are
    // unbounded text in the schema, so these application limits keep them reasonable without a migration.
    public static class OrderConstraints
    {
        public const int ShippingRecipientNameMaxLength = 120;
        public const int ShippingPhoneMaxLength = 40;
        public const int ShippingAddressLineMaxLength = 200;
        public const int ShippingCityMaxLength = 100;
        public const int ShippingPostalCodeMaxLength = 32;
        public const int ShippingCountryMaxLength = 100;
        public const int ShippingNotesMaxLength = 500;
        public const int ShippingCarrierMaxLength = 128;
        public const int TrackingNumberMaxLength = 128;
        public const int TrackingUrlMaxLength = 2048;
        public const int AdminNoteMaxLength = 2000;
        public const int FulfillmentStatusMaxLength = 24;
    }
}
