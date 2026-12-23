namespace BlazorShop.Domain.Entities.Payment
{
    public static class OrderLifecyclePolicy
    {
        public static bool CanFulfill(Order order, out string? reason)
        {
            ArgumentNullException.ThrowIfNull(order);

            if (order.FulfillmentStatus == FulfillmentStatus.ReviewRequired)
            {
                reason = "The legacy fulfillment state requires manual review before fulfillment can continue.";
                return false;
            }

            if (order.OrderStatus is OrderStatus.Cancelled or OrderStatus.Completed)
            {
                reason = $"Orders in {order.OrderStatus} state cannot be fulfilled.";
                return false;
            }

            if (order.PaymentMethod != OrderPaymentMethod.CashOnDelivery
                && order.PaymentStatus != OrderPaymentStatus.Paid)
            {
                reason = $"Unpaid {order.PaymentMethod} orders cannot be fulfilled.";
                return false;
            }

            if (order.OrderStatus != OrderStatus.Confirmed)
            {
                reason = "Only confirmed orders can be fulfilled.";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>True when both the order and its payment were cancelled.</summary>
        public static bool IsCancelled(Order order)
        {
            ArgumentNullException.ThrowIfNull(order);

            return order.OrderStatus == OrderStatus.Cancelled
                && order.PaymentStatus == OrderPaymentStatus.Cancelled;
        }

        /// <summary>
        /// Whether an admin may cancel an unpaid, unfulfilled card or bank-transfer order. Card
        /// orders start as <see cref="OrderStatus.Pending"/> and bank-transfer orders as
        /// <see cref="OrderStatus.Confirmed"/>, both with payment pending and stock reserved.
        /// Cash-on-delivery stock is consumed at checkout and has no restock path, so it is refused.
        /// </summary>
        public static bool CanCancel(Order order, out string? reason)
        {
            ArgumentNullException.ThrowIfNull(order);

            if (order.PaymentMethod == OrderPaymentMethod.CashOnDelivery)
            {
                reason = "Cash-on-delivery orders cannot be cancelled here: their stock was already committed at checkout.";
                return false;
            }

            if (order.PaymentMethod is not (OrderPaymentMethod.Stripe or OrderPaymentMethod.BankTransfer))
            {
                reason = $"Orders with payment method {order.PaymentMethod} cannot be cancelled here.";
                return false;
            }

            if (order.PaymentStatus != OrderPaymentStatus.Pending)
            {
                reason = $"Only orders awaiting payment can be cancelled. This order's payment is {order.PaymentStatus}.";
                return false;
            }

            if (order.FulfillmentStatus != FulfillmentStatus.NotStarted)
            {
                reason = $"Orders whose fulfillment has started cannot be cancelled. Fulfillment is {order.FulfillmentStatus}.";
                return false;
            }

            if (order.OrderStatus is not (OrderStatus.Pending or OrderStatus.Confirmed))
            {
                reason = $"Orders in {order.OrderStatus} state cannot be cancelled.";
                return false;
            }

            reason = null;
            return true;
        }

        public static bool CanTransitionFulfillment(
            FulfillmentStatus current,
            FulfillmentStatus target,
            out bool alreadyApplied)
        {
            alreadyApplied = current == target;
            if (alreadyApplied)
            {
                return true;
            }

            return (current, target) switch
            {
                (FulfillmentStatus.NotStarted, FulfillmentStatus.Shipped) => true,
                (FulfillmentStatus.Shipped, FulfillmentStatus.InTransit) => true,
                (FulfillmentStatus.InTransit, FulfillmentStatus.OutForDelivery) => true,
                (FulfillmentStatus.InTransit, FulfillmentStatus.Delivered) => true,
                (FulfillmentStatus.OutForDelivery, FulfillmentStatus.Delivered) => true,
                _ => false,
            };
        }

        public static bool CanTransitionFulfillment(
            Order order,
            FulfillmentStatus target,
            out bool alreadyApplied)
        {
            ArgumentNullException.ThrowIfNull(order);

            if (CanTransitionFulfillment(order.FulfillmentStatus, target, out alreadyApplied))
            {
                return true;
            }

            return target == FulfillmentStatus.Delivered
                && order.FulfillmentStatus == FulfillmentStatus.Shipped
                && HasLegacyUnknownShippedOn(order);
        }

        public static bool HasLegacyUnknownShippedOn(Order order)
        {
            ArgumentNullException.ThrowIfNull(order);

            if (order.ShippedOn.HasValue || string.IsNullOrWhiteSpace(order.LegacyShippingStatus))
            {
                return false;
            }

            var legacyStatus = order.LegacyShippingStatus.Trim();
            return legacyStatus.Equals("Shipped", StringComparison.OrdinalIgnoreCase)
                || legacyStatus.Equals("InTransit", StringComparison.OrdinalIgnoreCase)
                || legacyStatus.Equals("OutForDelivery", StringComparison.OrdinalIgnoreCase);
        }

        public static CoordinatedPaymentTransition GetStripeTerminalTransition(
            Order order,
            PaymentTransactionStatus transactionStatus)
        {
            ArgumentNullException.ThrowIfNull(order);

            var paymentStatus = transactionStatus switch
            {
                PaymentTransactionStatus.Paid => OrderPaymentStatus.Paid,
                PaymentTransactionStatus.Failed => OrderPaymentStatus.Failed,
                PaymentTransactionStatus.Cancelled => OrderPaymentStatus.Cancelled,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(transactionStatus),
                    transactionStatus,
                    "A Stripe payment transition must be terminal."),
            };
            var reservationStatus = transactionStatus == PaymentTransactionStatus.Paid
                ? InventoryReservationStatus.Consumed
                : InventoryReservationStatus.Released;
            return new CoordinatedPaymentTransition(
                GetOrderStatusAfterPayment(order, paymentStatus),
                paymentStatus,
                reservationStatus);
        }

        public static OrderStatus GetOrderStatusAfterPayment(Order order, OrderPaymentStatus paymentStatus)
        {
            ArgumentNullException.ThrowIfNull(order);

            return paymentStatus switch
            {
                OrderPaymentStatus.Paid when order.FulfillmentStatus == FulfillmentStatus.Delivered =>
                    OrderStatus.Completed,
                OrderPaymentStatus.Paid => OrderStatus.Confirmed,
                OrderPaymentStatus.Failed or OrderPaymentStatus.Cancelled => OrderStatus.Cancelled,
                _ => order.OrderStatus,
            };
        }
    }

    public sealed record CoordinatedPaymentTransition(
        OrderStatus OrderStatus,
        OrderPaymentStatus PaymentStatus,
        InventoryReservationStatus ReservationStatus);
}
