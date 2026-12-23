namespace BlazorShop.Infrastructure.Services.Admin
{
    using System.Text.Json;

    using BlazorShop.Application.DTOs;
    using BlazorShop.Application.DTOs.Admin.Audit;
    using BlazorShop.Application.DTOs.Admin.PaymentEvents;
    using BlazorShop.Application.Services.Contracts.Admin;
    using BlazorShop.Domain.Contracts;
    using BlazorShop.Domain.Entities.Payment;
    using BlazorShop.Infrastructure.Data;

    using Microsoft.EntityFrameworkCore;

    public sealed class AdminPaymentEventService : IAdminPaymentEventService
    {
        public const int MaxResolutionNoteLength = 2000;

        private const string Unresolved = "unresolved";
        private const string Resolved = "resolved";
        private const string All = "all";
        private const string InvalidStatusMessage = "Status must be unresolved, resolved or all.";

        private readonly AppDbContext _db;
        private readonly IAdminAuditService _auditService;

        public AdminPaymentEventService(AppDbContext db, IAdminAuditService auditService)
        {
            _db = db;
            _auditService = auditService;
        }

        public async Task<ServiceResponse<PagedResult<AdminPaymentEventDto>>> GetAsync(
            AdminPaymentEventQueryDto query,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);

            if (!TryFilter(query.Status, out var status, out var events))
            {
                return Failure<PagedResult<AdminPaymentEventDto>>(InvalidStatusMessage, ServiceResponseType.ValidationError);
            }

            var page = Math.Max(1, query.Page);
            var pageSize = Math.Clamp(query.PageSize, 1, 100);
            var total = await events.CountAsync(cancellationToken);
            var items = await Project(events
                    .OrderByDescending(providerEvent => providerEvent.ReceivedOn)
                    .ThenBy(providerEvent => providerEvent.Id)
                    .Skip(PageWindow.GetSkip(page, pageSize))
                    .Take(pageSize))
                .ToListAsync(cancellationToken);

            return Success(
                new PagedResult<AdminPaymentEventDto>
                {
                    Items = items,
                    PageNumber = page,
                    PageSize = pageSize,
                    TotalCount = total,
                },
                $"{status} payment events retrieved.");
        }

        public async Task<ServiceResponse<AdminPaymentEventCountDto>> CountAsync(
            string? status,
            CancellationToken cancellationToken = default)
        {
            if (!TryFilter(status, out var normalized, out var events))
            {
                return Failure<AdminPaymentEventCountDto>(InvalidStatusMessage, ServiceResponseType.ValidationError);
            }

            return Success(
                new AdminPaymentEventCountDto { Status = normalized, Count = await events.CountAsync(cancellationToken) },
                $"{normalized} payment events counted.");
        }

        public async Task<ServiceResponse<AdminPaymentEventDto>> ResolveAsync(
            Guid id,
            ResolvePaymentEventRequest request,
            string? resolvedByUserId,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var note = request.ResolutionNote?.Trim();
            if (id == Guid.Empty)
            {
                return Failure<AdminPaymentEventDto>("Payment event id is required.", ServiceResponseType.ValidationError);
            }

            if (string.IsNullOrEmpty(note))
            {
                return Failure<AdminPaymentEventDto>(
                    "A resolution note is required: record what was done in Stripe (refund, manual reconciliation).",
                    ServiceResponseType.ValidationError);
            }

            if (note.Length > MaxResolutionNoteLength)
            {
                return Failure<AdminPaymentEventDto>(
                    $"The resolution note must be {MaxResolutionNoteLength:N0} characters or fewer.",
                    ServiceResponseType.ValidationError);
            }

            var existing = await FindAsync(id, cancellationToken);
            if (existing is null)
            {
                return Failure<AdminPaymentEventDto>("Payment event not found.", ServiceResponseType.NotFound);
            }

            if (existing.Outcome != PaymentProviderEventOutcome.RequiresAttention.ToString())
            {
                return Failure<AdminPaymentEventDto>(
                    "Only payment events that require attention can be resolved.",
                    ServiceResponseType.Conflict);
            }

            // Atomic: of concurrent or repeated resolves exactly one records the note and the audit.
            var now = DateTime.UtcNow;
            var updated = await _db.PaymentProviderEvents
                .Where(providerEvent => providerEvent.Id == id
                    && providerEvent.ProcessingOutcome == PaymentProviderEventOutcome.RequiresAttention
                    && providerEvent.ResolvedOn == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(providerEvent => providerEvent.ResolvedOn, now)
                        .SetProperty(providerEvent => providerEvent.ResolvedByUserId, resolvedByUserId)
                        .SetProperty(providerEvent => providerEvent.ResolutionNote, note),
                    cancellationToken);

            var current = await FindAsync(id, cancellationToken);
            if (updated == 1)
            {
                await _auditService.LogAsync(new CreateAdminAuditLogDto
                {
                    Action = "PaymentEvent.AttentionResolved",
                    EntityType = "PaymentEvent",
                    EntityId = id.ToString(),
                    Summary = "Payment event requiring attention resolved by admin.",
                    MetadataJson = JsonSerializer.Serialize(new
                    {
                        current!.ProviderEventId,
                        current.OrderId,
                        ResolutionNote = note,
                    }),
                });
                return Success(current, "Payment event resolved.");
            }

            return current?.ResolvedOn is not null
                ? Success(current, "Payment event is already resolved.")
                : Failure<AdminPaymentEventDto>("The payment event changed while it was being resolved.", ServiceResponseType.Conflict);
        }

        private bool TryFilter(string? status, out string normalized, out IQueryable<PaymentProviderEvent> events)
        {
            normalized = string.IsNullOrWhiteSpace(status) ? Unresolved : status.Trim().ToLowerInvariant();
            events = _db.PaymentProviderEvents
                .AsNoTracking()
                .Where(providerEvent => providerEvent.ProcessingOutcome == PaymentProviderEventOutcome.RequiresAttention);
            switch (normalized)
            {
                case Unresolved:
                    events = events.Where(providerEvent => providerEvent.ResolvedOn == null);
                    return true;
                case Resolved:
                    events = events.Where(providerEvent => providerEvent.ResolvedOn != null);
                    return true;
                case All:
                    return true;
                default:
                    return false;
            }
        }

        private Task<AdminPaymentEventDto?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Project(_db.PaymentProviderEvents.AsNoTracking().Where(providerEvent => providerEvent.Id == id))
                .SingleOrDefaultAsync(cancellationToken);

        private static IQueryable<AdminPaymentEventDto> Project(IQueryable<PaymentProviderEvent> events) =>
            events.Select(providerEvent => new AdminPaymentEventDto
            {
                Id = providerEvent.Id,
                ProviderEventId = providerEvent.ProviderEventId,
                EventType = providerEvent.EventType,
                Outcome = providerEvent.ProcessingOutcome.ToString(),
                OrderId = providerEvent.OrderId,
                OrderReference = providerEvent.Order != null ? providerEvent.Order.Reference : null,
                PaymentTransactionId = providerEvent.PaymentTransactionId,
                ExpectedAmountMinor = providerEvent.PaymentTransaction != null
                    ? providerEvent.PaymentTransaction.ExpectedAmountMinor
                    : null,
                Currency = providerEvent.PaymentTransaction != null ? providerEvent.PaymentTransaction.Currency : null,
                FailureReason = providerEvent.FailureReason,
                ReceivedOn = providerEvent.ReceivedOn,
                ProcessedOn = providerEvent.ProcessedOn,
                ResolvedOn = providerEvent.ResolvedOn,
                ResolvedByUserId = providerEvent.ResolvedByUserId,
                ResolutionNote = providerEvent.ResolutionNote,
            });

        private static ServiceResponse<T> Success<T>(T payload, string message) =>
            new(true, message) { Payload = payload, ResponseType = ServiceResponseType.Success };

        private static ServiceResponse<T> Failure<T>(string message, ServiceResponseType responseType) =>
            new(false, message) { ResponseType = responseType };
    }
}
