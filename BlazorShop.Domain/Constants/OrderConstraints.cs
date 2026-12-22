namespace BlazorShop.Domain.Constants
{
    // AdminNote and FulfillmentStatus mirror the EF column lengths. The tracking columns are
    // unbounded text in the schema, so these application limits keep them reasonable without a migration.
    public static class OrderConstraints
    {
        public const int ShippingCarrierMaxLength = 128;
        public const int TrackingNumberMaxLength = 128;
        public const int TrackingUrlMaxLength = 2048;
        public const int AdminNoteMaxLength = 2000;
        public const int FulfillmentStatusMaxLength = 24;
    }
}
