namespace BlazorShop.Tests.Domain.Payment
{
    using BlazorShop.Domain.Entities.Payment;

    using Xunit;

    public sealed class OrderLifecyclePolicyTests
    {
        public static TheoryData<FulfillmentStatus, FulfillmentStatus, bool> FulfillmentTransitions => new()
        {
            { FulfillmentStatus.NotStarted, FulfillmentStatus.NotStarted, true },
            { FulfillmentStatus.NotStarted, FulfillmentStatus.Shipped, true },
            { FulfillmentStatus.NotStarted, FulfillmentStatus.Delivered, false },
            { FulfillmentStatus.Shipped, FulfillmentStatus.InTransit, true },
            { FulfillmentStatus.Shipped, FulfillmentStatus.Delivered, false },
            { FulfillmentStatus.InTransit, FulfillmentStatus.OutForDelivery, true },
            { FulfillmentStatus.InTransit, FulfillmentStatus.Delivered, true },
            { FulfillmentStatus.OutForDelivery, FulfillmentStatus.Delivered, true },
            { FulfillmentStatus.Delivered, FulfillmentStatus.Shipped, false },
        };

        [Theory]
        [MemberData(nameof(FulfillmentTransitions))]
        public void FulfillmentTransitionTable_AllowsOnlyDocumentedForwardEdges(
            FulfillmentStatus current,
            FulfillmentStatus target,
            bool expected)
        {
            Assert.Equal(
                expected,
                OrderLifecyclePolicy.CanTransitionFulfillment(current, target, out var alreadyApplied));
            Assert.Equal(current == target, alreadyApplied);
        }

        [Fact]
        public void CashOnDelivery_CanFulfillWhilePaymentIsPending()
        {
            var order = CreateOrder(OrderPaymentMethod.CashOnDelivery, OrderPaymentStatus.Pending);

            Assert.True(OrderLifecyclePolicy.CanFulfill(order, out var reason));
            Assert.Null(reason);
        }

        [Theory]
        [InlineData(OrderPaymentMethod.Stripe)]
        [InlineData(OrderPaymentMethod.BankTransfer)]
        public void NonCashOnDelivery_CannotFulfillBeforePayment(OrderPaymentMethod method)
        {
            var order = CreateOrder(method, OrderPaymentStatus.Pending);

            Assert.False(OrderLifecyclePolicy.CanFulfill(order, out var reason));
            Assert.Contains("Unpaid", reason);
        }

        [Fact]
        public void PaidConfirmedStripeOrder_CanFulfill()
        {
            var order = CreateOrder(OrderPaymentMethod.Stripe, OrderPaymentStatus.Paid);

            Assert.True(OrderLifecyclePolicy.CanFulfill(order, out var reason));
            Assert.Null(reason);
        }

        [Fact]
        public void LegacyReviewRequiredOrder_CannotBeFulfilled()
        {
            var order = CreateOrder(OrderPaymentMethod.Stripe, OrderPaymentStatus.Paid);
            order.FulfillmentStatus = FulfillmentStatus.ReviewRequired;

            Assert.False(OrderLifecyclePolicy.CanFulfill(order, out var reason));
            Assert.Contains("manual review", reason);
        }

        [Theory]
        [InlineData(OrderStatus.Cancelled)]
        [InlineData(OrderStatus.Completed)]
        public void TerminalOrder_CannotFulfill(OrderStatus status)
        {
            var order = CreateOrder(OrderPaymentMethod.Stripe, OrderPaymentStatus.Paid);
            order.OrderStatus = status;

            Assert.False(OrderLifecyclePolicy.CanFulfill(order, out var reason));
            Assert.Contains("cannot be fulfilled", reason);
        }

        [Theory]
        [InlineData(PaymentTransactionStatus.Paid, OrderPaymentStatus.Paid, InventoryReservationStatus.Consumed, OrderStatus.Confirmed)]
        [InlineData(PaymentTransactionStatus.Failed, OrderPaymentStatus.Failed, InventoryReservationStatus.Released, OrderStatus.Cancelled)]
        [InlineData(PaymentTransactionStatus.Cancelled, OrderPaymentStatus.Cancelled, InventoryReservationStatus.Released, OrderStatus.Cancelled)]
        public void StripeTerminalTransition_CoordinatesAllThreeLifecycleEffects(
            PaymentTransactionStatus transactionStatus,
            OrderPaymentStatus paymentStatus,
            InventoryReservationStatus reservationStatus,
            OrderStatus orderStatus)
        {
            var order = CreateOrder(OrderPaymentMethod.Stripe, OrderPaymentStatus.Pending);

            var transition = OrderLifecyclePolicy.GetStripeTerminalTransition(order, transactionStatus);

            Assert.Equal(paymentStatus, transition.PaymentStatus);
            Assert.Equal(reservationStatus, transition.ReservationStatus);
            Assert.Equal(orderStatus, transition.OrderStatus);
        }

        [Fact]
        public void PaidDeliveredOrder_CompletesWithoutChangingFulfillment()
        {
            var order = CreateOrder(OrderPaymentMethod.Stripe, OrderPaymentStatus.Pending);
            order.FulfillmentStatus = FulfillmentStatus.Delivered;

            var transition = OrderLifecyclePolicy.GetStripeTerminalTransition(
                order,
                PaymentTransactionStatus.Paid);

            Assert.Equal(OrderStatus.Completed, transition.OrderStatus);
            Assert.Equal(FulfillmentStatus.Delivered, order.FulfillmentStatus);
        }

        [Theory]
        [InlineData(OrderPaymentMethod.Stripe, OrderStatus.Pending)]
        [InlineData(OrderPaymentMethod.BankTransfer, OrderStatus.Confirmed)]
        public void CanCancel_AllowsUnpaidUnfulfilledCardAndBankTransferOrders(
            OrderPaymentMethod method,
            OrderStatus orderStatus)
        {
            var order = CreateOrder(method, OrderPaymentStatus.Pending);
            order.OrderStatus = orderStatus;

            Assert.True(OrderLifecyclePolicy.CanCancel(order, out var reason));
            Assert.Null(reason);
        }

        [Theory]
        [InlineData(OrderPaymentMethod.CashOnDelivery, OrderPaymentStatus.Pending, FulfillmentStatus.NotStarted, OrderStatus.Confirmed, "Cash-on-delivery")]
        [InlineData(OrderPaymentMethod.Unknown, OrderPaymentStatus.Pending, FulfillmentStatus.NotStarted, OrderStatus.Pending, "payment method Unknown")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Paid, FulfillmentStatus.NotStarted, OrderStatus.Confirmed, "payment is Paid")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Failed, FulfillmentStatus.NotStarted, OrderStatus.Cancelled, "payment is Failed")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Cancelled, FulfillmentStatus.NotStarted, OrderStatus.Cancelled, "payment is Cancelled")]
        [InlineData(OrderPaymentMethod.BankTransfer, OrderPaymentStatus.Pending, FulfillmentStatus.Shipped, OrderStatus.Confirmed, "Fulfillment is Shipped")]
        [InlineData(OrderPaymentMethod.BankTransfer, OrderPaymentStatus.Pending, FulfillmentStatus.ReviewRequired, OrderStatus.Confirmed, "Fulfillment is ReviewRequired")]
        [InlineData(OrderPaymentMethod.BankTransfer, OrderPaymentStatus.Pending, FulfillmentStatus.NotStarted, OrderStatus.Cancelled, "Cancelled state")]
        [InlineData(OrderPaymentMethod.Stripe, OrderPaymentStatus.Pending, FulfillmentStatus.NotStarted, OrderStatus.Completed, "Completed state")]
        public void CanCancel_RefusesEverythingElseWithAReason(
            OrderPaymentMethod method,
            OrderPaymentStatus paymentStatus,
            FulfillmentStatus fulfillmentStatus,
            OrderStatus orderStatus,
            string expectedReason)
        {
            var order = CreateOrder(method, paymentStatus);
            order.FulfillmentStatus = fulfillmentStatus;
            order.OrderStatus = orderStatus;

            Assert.False(OrderLifecyclePolicy.CanCancel(order, out var reason));
            Assert.Contains(expectedReason, reason, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(OrderStatus.Cancelled, OrderPaymentStatus.Cancelled, true)]
        [InlineData(OrderStatus.Cancelled, OrderPaymentStatus.Failed, false)]
        [InlineData(OrderStatus.Pending, OrderPaymentStatus.Cancelled, false)]
        [InlineData(OrderStatus.Confirmed, OrderPaymentStatus.Pending, false)]
        public void IsCancelled_RequiresBothOrderAndPaymentCancelled(
            OrderStatus orderStatus,
            OrderPaymentStatus paymentStatus,
            bool expected)
        {
            var order = CreateOrder(OrderPaymentMethod.BankTransfer, paymentStatus);
            order.OrderStatus = orderStatus;

            Assert.Equal(expected, OrderLifecyclePolicy.IsCancelled(order));
        }

        private static Order CreateOrder(OrderPaymentMethod method, OrderPaymentStatus paymentStatus) => new()
        {
            OrderStatus = OrderStatus.Confirmed,
            PaymentMethod = method,
            PaymentStatus = paymentStatus,
        };
    }
}
