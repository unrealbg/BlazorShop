namespace BlazorShop.Infrastructure.Services.Admin
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.Orders;
    using BlazorShop.Application.DTOs.Payment;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Application.Services.Contracts.Payment;
    using BlazorShop.Application.Services.Payment;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Contracts.Payment;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;

    using FluentValidation;

    using Microsoft.EntityFrameworkCore;

    public class AdminOrderService : IAdminOrderService
    {
        private readonly AppDbContext _db;
        private readonly IOrderTrackingService _trackingService;
        private readonly IAdminAuditService _auditService;
        private readonly IInventoryReservationService _inventoryReservationService;
        private readonly IStripeOrderReconciler _stripeOrderReconciler;
        private readonly IValidator<UpdateTrackingRequest> _trackingValidator;
        private readonly IValidator<UpdateShippingStatusRequest> _shippingStatusValidator;
        private readonly IValidator<UpdateOrderAdminNoteRequest> _adminNoteValidator;

        public AdminOrderService(
            AppDbContext db,
            IOrderTrackingService trackingService,
            IAdminAuditService auditService,
            IInventoryReservationService inventoryReservationService,
            IStripeOrderReconciler stripeOrderReconciler,
            IValidator<UpdateTrackingRequest> trackingValidator,
            IValidator<UpdateShippingStatusRequest> shippingStatusValidator,
            IValidator<UpdateOrderAdminNoteRequest> adminNoteValidator)
        {
            _db = db;
            _trackingService = trackingService;
            _auditService = auditService;
            _inventoryReservationService = inventoryReservationService;
            _stripeOrderReconciler = stripeOrderReconciler;
            _trackingValidator = trackingValidator;
            _shippingStatusValidator = shippingStatusValidator;
            _adminNoteValidator = adminNoteValidator;
        }

        public async Task<PagedResult<GetOrder>> GetAsync(AdminOrderQueryDto query)
        {
            ArgumentNullException.ThrowIfNull(query);

            var pageNumber = Math.Max(1, query.PageNumber);
            var pageSize = Math.Clamp(query.PageSize, 1, 100);
            var orders = _db.Orders.Include(order => order.Lines).AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(query.SearchTerm))
            {
                var search = query.SearchTerm.Trim().ToLowerInvariant();
                var matchingUserIds = await _db.Users
                    .AsNoTracking()
                    .Where(user =>
                        (user.Email != null && user.Email.ToLower().Contains(search)) ||
                        (user.UserName != null && user.UserName.ToLower().Contains(search)) ||
                        user.FullName.ToLower().Contains(search))
                    .Select(user => user.Id)
                    .ToArrayAsync();

                orders = orders.Where(order =>
                    order.Reference.ToLower().Contains(search) ||
                    matchingUserIds.Contains(order.UserId));
            }

            if (query.OrderStatus.HasValue)
            {
                orders = orders.Where(order => order.OrderStatus == query.OrderStatus.Value);
            }

            if (query.PaymentStatus.HasValue)
            {
                orders = orders.Where(order => order.PaymentStatus == query.PaymentStatus.Value);
            }

            if (query.FulfillmentStatus.HasValue)
            {
                orders = orders.Where(order => order.FulfillmentStatus == query.FulfillmentStatus.Value);
            }

            if (query.FromUtc.HasValue)
            {
                orders = orders.Where(order => order.CreatedOn >= EnsureUtc(query.FromUtc.Value));
            }

            if (query.ToUtc.HasValue)
            {
                orders = orders.Where(order => order.CreatedOn <= EnsureUtc(query.ToUtc.Value));
            }

            var total = await orders.CountAsync();
            var page = await orders
                .OrderByDescending(order => order.CreatedOn)
                .Skip(PageWindow.GetSkip(pageNumber, pageSize))
                .Take(pageSize)
                .ToListAsync();

            return new PagedResult<GetOrder>
            {
                Items = await MapOrdersAsync(page),
                PageNumber = pageNumber,
                PageSize = pageSize,
                TotalCount = total,
            };
        }

        public async Task<ServiceResponse<GetOrder>> GetByIdAsync(Guid id)
        {
            var order = await GetOrderEntityAsync(id);
            return order is null
                ? Failure("Order not found.", ServiceResponseType.NotFound)
                : Success((await MapOrdersAsync(new[] { order })).Single(), "Order retrieved successfully.");
        }

        public async Task<ServiceResponse<GetOrder>> UpdateTrackingAsync(Guid id, UpdateTrackingRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (id == Guid.Empty)
            {
                return Failure("Order id is required.", ServiceResponseType.ValidationError);
            }

            var validationError = await ValidateAsync(_trackingValidator, request);
            if (validationError is not null)
            {
                return validationError;
            }

            request = new UpdateTrackingRequest
            {
                Carrier = request.Carrier?.Trim() ?? string.Empty,
                TrackingNumber = request.TrackingNumber?.Trim() ?? string.Empty,
                TrackingUrl = request.TrackingUrl?.Trim() ?? string.Empty,
            };

            var updated = await _trackingService.UpdateTrackingDetailsAsync(
                id,
                request.Carrier,
                request.TrackingNumber,
                request.TrackingUrl);

            if (!updated.Success)
            {
                return Failure(updated.ErrorMessage ?? "Tracking could not be updated.", ToResponseType(updated.Outcome));
            }

            var order = await GetOrderEntityAsync(id);
            if (updated.Outcome == OrderTrackingTransitionOutcome.Applied)
            {
                await LogAsync("Order.TrackingUpdated", id, "Order tracking updated.", request);
            }
            return Success((await MapOrdersAsync(new[] { order! })).Single(), "Order tracking updated successfully.");
        }

        public async Task<ServiceResponse<GetOrder>> UpdateShippingStatusAsync(Guid id, UpdateShippingStatusRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (id == Guid.Empty)
            {
                return Failure("Order id is required.", ServiceResponseType.ValidationError);
            }

            var validationError = await ValidateAsync(_shippingStatusValidator, request);
            if (validationError is not null)
            {
                return validationError;
            }

            if (!Enum.TryParse<FulfillmentStatus>(request.FulfillmentStatus.Trim(), true, out var fulfillmentStatus)
                || !Enum.IsDefined(fulfillmentStatus))
            {
                return Failure("Fulfillment status is invalid.", ServiceResponseType.ValidationError);
            }

            var updated = await _trackingService.TransitionFulfillmentAsync(
                id,
                fulfillmentStatus.ToString(),
                request.ShippedOn,
                request.DeliveredOn);

            if (!updated.Success)
            {
                return Failure(updated.ErrorMessage ?? "Fulfillment could not be updated.", ToResponseType(updated.Outcome));
            }

            var order = await GetOrderEntityAsync(id);
            if (updated.Outcome == OrderTrackingTransitionOutcome.Applied)
            {
                await LogAsync("Order.FulfillmentStatusUpdated", id, "Order fulfillment status updated.", request);
            }
            return Success((await MapOrdersAsync(new[] { order! })).Single(), "Order shipping status updated successfully.");
        }

        public async Task<ServiceResponse<GetOrder>> UpdateAdminNoteAsync(Guid id, UpdateOrderAdminNoteRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (id == Guid.Empty)
            {
                return Failure("Order id is required.", ServiceResponseType.ValidationError);
            }

            var validationError = await ValidateAsync(_adminNoteValidator, request);
            if (validationError is not null)
            {
                return validationError;
            }

            var order = await _db.Orders.Include(item => item.Lines).FirstOrDefaultAsync(item => item.Id == id);
            if (order is null)
            {
                return Failure("Order not found.", ServiceResponseType.NotFound);
            }

            order.AdminNote = string.IsNullOrWhiteSpace(request.AdminNote) ? null : request.AdminNote.Trim();
            await _db.SaveChangesAsync();
            await LogAsync("Order.AdminNoteUpdated", id, "Order admin note updated.", new { HasNote = !string.IsNullOrWhiteSpace(order.AdminNote) });

            return Success((await MapOrdersAsync(new[] { order })).Single(), "Order admin note updated successfully.");
        }

        public async Task<ServiceResponse<GetOrder>> CancelOrderAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (id == Guid.Empty)
            {
                return Failure("Order id is required.", ServiceResponseType.ValidationError);
            }

            var order = await GetOrderEntityAsync(id);
            if (order is null)
            {
                return Failure("Order not found.", ServiceResponseType.NotFound);
            }

            // Repeating a cancel is a no-op: no second audit entry and no inventory work.
            if (OrderLifecyclePolicy.IsCancelled(order))
            {
                return await SuccessAsync(order, "Order is already cancelled.");
            }

            if (!OrderLifecyclePolicy.CanCancel(order, out var reason))
            {
                return Failure(reason ?? "This order cannot be cancelled.", ServiceResponseType.Conflict);
            }

            return order.PaymentMethod == OrderPaymentMethod.BankTransfer
                ? await CancelBankTransferOrderAsync(order, cancellationToken)
                : await CancelStripeOrderAsync(order, cancellationToken);
        }

        private async Task<ServiceResponse<GetOrder>> CancelBankTransferOrderAsync(Order order, CancellationToken cancellationToken)
        {
            // One locked transaction sets the order and payment to Cancelled and releases the
            // reserved stock exactly once (OrderLifecyclePolicy.GetOrderStatusAfterPayment).
            var transition = await _inventoryReservationService.TransitionOrderAsync(
                order.Id,
                OrderPaymentStatus.Cancelled,
                InventoryReservationStatus.Released,
                cancellationToken);
            switch (transition.Outcome)
            {
                case InventoryTransitionOutcome.Applied:
                    var cancelled = await GetOrderEntityAsync(order.Id);
                    var releasedReservations = await _db.InventoryReservations
                        .AsNoTracking()
                        .CountAsync(
                            reservation => reservation.OrderId == order.Id
                                && reservation.Status == InventoryReservationStatus.Released,
                            cancellationToken);
                    await LogAsync(
                        "Order.Cancelled",
                        order.Id,
                        "Order cancelled by admin; reserved stock released.",
                        new
                        {
                            PaymentMethod = order.PaymentMethod.ToString(),
                            PreviousPaymentStatus = order.PaymentStatus.ToString(),
                            NewPaymentStatus = cancelled!.PaymentStatus.ToString(),
                            Source = "AdminLocal",
                            ReleasedReservations = releasedReservations,
                            InventoryNote = transition.ErrorMessage,
                        });
                    return await SuccessAsync(cancelled, "Order cancelled and reserved stock released.");
                case InventoryTransitionOutcome.AlreadyApplied:
                    return await ResolveConcurrentCancelAsync(order.Id);
                case InventoryTransitionOutcome.OrderNotFound:
                    return Failure("Order not found.", ServiceResponseType.NotFound);
                default:
                    return Failure(
                        transition.ErrorMessage ?? "The order's inventory could not be released, so it was not cancelled.",
                        ServiceResponseType.Conflict);
            }
        }

        private async Task<ServiceResponse<GetOrder>> CancelStripeOrderAsync(Order order, CancellationToken cancellationToken)
        {
            // Never release card-order stock locally: Stripe must confirm the session expired
            // unpaid (the reconciler expires an open session and re-reads it first).
            var reconciliation = await _stripeOrderReconciler.ReconcileAsync(order.Id, cancellationToken);
            switch (reconciliation.Outcome)
            {
                case StripeOrderReconciliationOutcome.ReconciledCancelled:
                    var cancelled = await GetOrderEntityAsync(order.Id);
                    await LogAsync(
                        "Order.Cancelled",
                        order.Id,
                        "Order cancelled by admin after Stripe confirmed the payment session expired unpaid; reserved stock released.",
                        new
                        {
                            PaymentMethod = order.PaymentMethod.ToString(),
                            PreviousPaymentStatus = order.PaymentStatus.ToString(),
                            NewPaymentStatus = cancelled!.PaymentStatus.ToString(),
                            Source = "StripeConfirmed",
                            reconciliation.PaymentTransactionId,
                        });
                    return await SuccessAsync(cancelled, "Order cancelled and reserved stock released.");
                case StripeOrderReconciliationOutcome.ReconciledPaid:
                    await LogAsync(
                        "Order.CancelRejectedPaid",
                        order.Id,
                        "Admin cancel attempt found the order paid in Stripe; it was marked Paid instead.",
                        new
                        {
                            PaymentMethod = order.PaymentMethod.ToString(),
                            PreviousPaymentStatus = order.PaymentStatus.ToString(),
                            NewPaymentStatus = OrderPaymentStatus.Paid.ToString(),
                            Source = "StripeConfirmed",
                            reconciliation.PaymentTransactionId,
                        });
                    return Failure(
                        "Stripe confirmed this order was already paid. The order has been marked as Paid and cannot be cancelled.",
                        ServiceResponseType.Conflict);
                case StripeOrderReconciliationOutcome.AlreadyTerminal:
                    return await ResolveConcurrentCancelAsync(order.Id);
                case StripeOrderReconciliationOutcome.StillOpen:
                    return StripeNotCancelled("Stripe still reports the card payment session as open.", "Try again later.");
                case StripeOrderReconciliationOutcome.MissingProviderSession:
                    return StripeNotCancelled("This card order has no recorded Stripe session, so its payment cannot be checked.", "Review it manually.");
                case StripeOrderReconciliationOutcome.MissingInitializationSnapshot:
                    return StripeNotCancelled("The stored Stripe checkout details for this order are missing, so its payment cannot be verified.", "Review it manually.");
                case StripeOrderReconciliationOutcome.StripeDisabled:
                    return StripeNotCancelled("Card payments are disabled, so Stripe cannot confirm this order's payment status.", "Enable Stripe or review it manually.");
                case StripeOrderReconciliationOutcome.NotFound:
                    return StripeNotCancelled("This card order has no Stripe payment record, so it cannot be cancelled safely.", "Review it manually.");
                default:
                    return StripeNotCancelled("Stripe could not confirm the card payment status.", "Try again later.");
            }
        }

        /// <summary>
        /// The order changed under the cancel (a second admin click, a webhook or the sweeper):
        /// already cancelled is a success without a second audit entry, anything else a conflict.
        /// </summary>
        private async Task<ServiceResponse<GetOrder>> ResolveConcurrentCancelAsync(Guid id)
        {
            var current = await GetOrderEntityAsync(id);
            if (current is null)
            {
                return Failure("Order not found.", ServiceResponseType.NotFound);
            }

            return OrderLifecyclePolicy.IsCancelled(current)
                ? await SuccessAsync(current, "Order is already cancelled.")
                : Failure(
                    $"The order can no longer be cancelled. Its payment is {current.PaymentStatus}.",
                    ServiceResponseType.Conflict);
        }

        private static ServiceResponse<GetOrder> StripeNotCancelled(string cause, string action) =>
            Failure($"{cause} The order was not cancelled and its stock remains reserved. {action}", ServiceResponseType.Conflict);

        private async Task<ServiceResponse<GetOrder>> SuccessAsync(Order order, string message) =>
            Success((await MapOrdersAsync(new[] { order })).Single(), message);

        private async Task<Order?> GetOrderEntityAsync(Guid id)
        {
            return id == Guid.Empty
                ? null
                : await _db.Orders.Include(order => order.Lines).AsNoTracking().FirstOrDefaultAsync(order => order.Id == id);
        }

        private async Task<IReadOnlyList<GetOrder>> MapOrdersAsync(IReadOnlyCollection<Order> orders)
        {
            // One query for the whole page, never one per order.
            var orderIds = orders.Select(order => order.Id).ToArray();
            var ordersRequiringAttention = orderIds.Length == 0
                ? new HashSet<Guid>()
                : (await _db.PaymentProviderEvents
                    .AsNoTracking()
                    .Where(providerEvent => providerEvent.OrderId.HasValue
                        && orderIds.Contains(providerEvent.OrderId.Value)
                        && providerEvent.ProcessingOutcome == PaymentProviderEventOutcome.RequiresAttention
                        && providerEvent.ResolvedOn == null)
                    .Select(providerEvent => providerEvent.OrderId!.Value)
                    .Distinct()
                    .ToListAsync())
                    .ToHashSet();
            IReadOnlyList<GetOrder> result = orders.Select(order =>
            {
                return new GetOrder
                {
                    Id = order.Id,
                    Reference = order.Reference,
                    OrderStatus = order.OrderStatus.ToString(),
                    PaymentStatus = order.PaymentStatus.ToString(),
                    PaymentMethod = order.PaymentMethod.ToString(),
                    FulfillmentStatus = order.FulfillmentStatus.ToString(),
                    TotalAmount = order.TotalAmount,
                    SubtotalAmount = OrderAmounts.Subtotal(order),
                    DiscountAmount = order.DiscountAmount,
                    ShippingAmount = order.ShippingAmount,
                    TaxAmount = order.TaxAmount,
                    Currency = order.Currency,
                    CreatedOn = order.CreatedOn,
                    ShippingCarrier = order.ShippingCarrier,
                    TrackingNumber = order.TrackingNumber,
                    TrackingUrl = order.TrackingUrl,
                    ShippedOn = order.ShippedOn,
                    DeliveredOn = order.DeliveredOn,
                    UserId = order.UserId,
                    CustomerName = order.CustomerNameSnapshot,
                    CustomerEmail = order.CustomerEmailSnapshot,
                    ShippingAddress = order.ShippingAddressSnapshot,
                    ShippingAddressDetails = OrderShippingAddress.Read(order),
                    BillingAddress = order.BillingAddressSnapshot,
                    AdminNote = order.AdminNote,
                    Version = order.Version,
                    RequiresPaymentAttention = ordersRequiringAttention.Contains(order.Id),
                    Lines = order.Lines.Select(line =>
                    {
                        return new GetOrderLine
                        {
                            ProductId = line.ProductId,
                            VariantId = line.ProductVariantId,
                            Quantity = line.Quantity,
                            UnitPrice = line.UnitPrice,
                            LineTotal = line.LineTotal,
                            ProductName = line.ProductNameSnapshot,
                            Sku = line.SkuSnapshot,
                            SizeScale = line.SizeScaleSnapshot,
                            SizeValue = line.SizeValueSnapshot,
                            Color = line.ColorSnapshot,
                        };
                    }),
                };
            }).ToArray();
            return result;
        }

        private async Task LogAsync(string action, Guid orderId, string summary, object metadata)
        {
            await _auditService.LogAsync(new CreateAdminAuditLogDto
            {
                Action = action,
                EntityType = "Order",
                EntityId = orderId.ToString(),
                Summary = summary,
                MetadataJson = JsonSerializer.Serialize(metadata),
            });
        }

        private static DateTime EnsureUtc(DateTime value)
        {
            return value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Local => value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            };
        }

        private static ServiceResponse<GetOrder> Success(GetOrder payload, string message)
        {
            return new ServiceResponse<GetOrder>(true, message, payload.Id)
            {
                Payload = payload,
                ResponseType = ServiceResponseType.Success,
            };
        }

        private static async Task<ServiceResponse<GetOrder>?> ValidateAsync<TRequest>(IValidator<TRequest> validator, TRequest request)
        {
            var result = await validator.ValidateAsync(request);
            return result.IsValid
                ? null
                : Failure(string.Join("; ", result.Errors.Select(error => error.ErrorMessage).Distinct()), ServiceResponseType.ValidationError);
        }

        private static ServiceResponse<GetOrder> Failure(string message, ServiceResponseType responseType)
        {
            return new ServiceResponse<GetOrder>(false, message)
            {
                ResponseType = responseType,
            };
        }

        private static ServiceResponseType ToResponseType(OrderTrackingTransitionOutcome outcome)
        {
            return outcome switch
            {
                OrderTrackingTransitionOutcome.NotFound => ServiceResponseType.NotFound,
                OrderTrackingTransitionOutcome.ValidationError => ServiceResponseType.ValidationError,
                _ => ServiceResponseType.Conflict,
            };
        }
    }
}
