namespace BlazorShop.Tests.Application.Validations
{
    using BlazorShop.Application.DTOs.Admin.Orders;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Validations.Orders;

    using Xunit;

    public class AdminOrderValidatorTests
    {
        private readonly UpdateTrackingRequestValidator _tracking = new();
        private readonly UpdateShippingStatusRequestValidator _shippingStatus = new();
        private readonly UpdateOrderAdminNoteRequestValidator _adminNote = new();

        public static TheoryData<string> UnsafeTrackingUrls => new()
        {
            "javascript:alert(1)",
            "JavaScript:alert(document.cookie)",
            " javascript:alert(1)",
            "java\tscript:alert(1)",
            "data:text/html,<script>alert(1)</script>",
            "vbscript:msgbox(1)",
            "//evil.test/track",
            "/relative/track",
            "file:///etc/passwd",
            "ftp://carrier.test/track",
            "https:evil.test",
            "https:\\\\evil.test",
            "https://",
            "https://user:pass@evil.test/track",
            "https://carrier.test/track?id=1 2",
            "not a url",
            "carrier.test/track",
        };

        [Theory]
        [InlineData("https://carrier.test/track?id=1Z123&lang=en")]
        [InlineData("http://carrier.test/track/1Z123")]
        [InlineData("HTTPS://Carrier.Test/Track")]
        [InlineData("  https://carrier.test/track  ")]
        [InlineData("")]
        [InlineData(null)]
        public void Tracking_AcceptsHttpAndHttpsUrlsOrNoUrl(string? url)
        {
            var result = _tracking.Validate(new UpdateTrackingRequest { Carrier = "UPS", TrackingNumber = "1Z123", TrackingUrl = url! });

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
        }

        [Theory]
        [MemberData(nameof(UnsafeTrackingUrls))]
        public void Tracking_RejectsUnsafeOrMalformedUrls(string url)
        {
            var result = _tracking.Validate(new UpdateTrackingRequest { Carrier = "UPS", TrackingNumber = "1Z123", TrackingUrl = url });

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.ErrorMessage == "Tracking URL must be an absolute http or https URL.");
        }

        [Fact]
        public void Tracking_RejectsOverlongUrl()
        {
            var url = "https://carrier.test/" + new string('a', 2048 - "https://carrier.test/".Length + 1);

            var result = _tracking.Validate(new UpdateTrackingRequest { TrackingUrl = url });

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.ErrorMessage == "Tracking URL must be 2048 characters or fewer.");
        }

        [Fact]
        public void Tracking_AcceptsUrlAtTheLengthLimit()
        {
            var url = "https://carrier.test/" + new string('a', 2048 - "https://carrier.test/".Length);

            Assert.True(_tracking.Validate(new UpdateTrackingRequest { TrackingUrl = url }).IsValid);
        }

        [Fact]
        public void Tracking_BoundsCarrierAndTrackingNumberOnTrimmedValues()
        {
            var atLimit = _tracking.Validate(new UpdateTrackingRequest
            {
                Carrier = "  " + new string('c', 128) + "  ",
                TrackingNumber = " " + new string('n', 128) + " ",
            });
            var overLimit = _tracking.Validate(new UpdateTrackingRequest
            {
                Carrier = new string('c', 129),
                TrackingNumber = new string('n', 129),
            });

            Assert.True(atLimit.IsValid, string.Join("; ", atLimit.Errors));
            Assert.Contains(overLimit.Errors, error => error.ErrorMessage == "Carrier must be 128 characters or fewer.");
            Assert.Contains(overLimit.Errors, error => error.ErrorMessage == "Tracking number must be 128 characters or fewer.");
        }

        [Theory]
        [InlineData("Shipped")]
        [InlineData("delivered")]
        [InlineData("ReviewRequired")]
        public void ShippingStatus_AcceptsKnownFulfillmentNames(string status)
        {
            Assert.True(_shippingStatus.Validate(new UpdateShippingStatusRequest { FulfillmentStatus = status }).IsValid);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        [InlineData("Lost")]
        [InlineData("1")]
        [InlineData("Shipped<script>")]
        [InlineData("OutForDeliveryOutForDeliveryX")]
        public void ShippingStatus_RejectsMissingUnknownNumericOrOverlongValues(string? status)
        {
            var result = _shippingStatus.Validate(new UpdateShippingStatusRequest { FulfillmentStatus = status! });

            Assert.False(result.IsValid);
            Assert.All(result.Errors, error => Assert.Equal("Fulfillment status is invalid.", error.ErrorMessage));
        }

        [Fact]
        public void AdminNote_IsBoundedByTheColumnLengthAfterTrimming()
        {
            Assert.True(_adminNote.Validate(new UpdateOrderAdminNoteRequest { AdminNote = null }).IsValid);
            Assert.True(_adminNote.Validate(new UpdateOrderAdminNoteRequest { AdminNote = new string('n', 2000) }).IsValid);
            Assert.True(_adminNote.Validate(new UpdateOrderAdminNoteRequest { AdminNote = "  " + new string('n', 2000) + "\n" }).IsValid);

            var result = _adminNote.Validate(new UpdateOrderAdminNoteRequest { AdminNote = new string('n', 2001) });

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.ErrorMessage == "Admin note must be 2,000 characters or fewer.");
        }
    }
}
