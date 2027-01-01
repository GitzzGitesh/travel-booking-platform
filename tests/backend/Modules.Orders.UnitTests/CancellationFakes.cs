using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Payments.Contracts;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>Refund cases in memory (ADR 0027, ADR 0037): the same instances are returned, as a tracked unit of work would.</summary>
internal sealed class FakeRefundCaseStore : IRefundCaseStore
{
    public List<RefundCase> Cases { get; } = [];

    public void Add(RefundCase refundCase) => Cases.Add(refundCase);

    public Task<RefundCase?> FindAsync(Guid caseId, CancellationToken cancellationToken) => Task.FromResult(Cases.SingleOrDefault(c => c.Id == caseId));

    public Task<RefundCase?> PeekAsync(Guid caseId, CancellationToken cancellationToken) => FindAsync(caseId, cancellationToken);

    public Task<IReadOnlyList<RefundCase>> FindForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RefundCase>>([.. Cases.Where(c => c.OrderId == orderId)]);

    public Task<IReadOnlyList<RefundCase>> FindPendingAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<RefundCase?> FindByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(Cases.SingleOrDefault(c => c.RequestedBy == staffId && c.IdempotencyKey == idempotencyKey));

    public Task<IReadOnlyList<RefundCase>> FindOverdueAsync(DateTimeOffset decidedBefore, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> HasConsumedAsync(Guid messageId, string handler, CancellationToken cancellationToken) => Task.FromResult(false);

    public void MarkConsumed(Guid messageId, string handler, DateTimeOffset at)
    {
    }
}

/// <summary>Customers' cancellation requests in memory (ADR 0029).</summary>
internal sealed class FakeCancellationRequestStore : ICancellationRequestStore
{
    public List<CancellationRequest> Requests { get; } = [];

    public void Add(CancellationRequest request) => Requests.Add(request);

    public Task<CancellationRequest?> FindAsync(Guid requestId, CancellationToken cancellationToken) => Task.FromResult(Requests.SingleOrDefault(r => r.Id == requestId));

    public Task<CancellationRequest?> PeekAsync(Guid requestId, CancellationToken cancellationToken) => FindAsync(requestId, cancellationToken);

    public Task<CancellationRequest?> FindByKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CancellationRequest?> FindOpenForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.SingleOrDefault(r => r.OrderId == orderId && r.Status is CancellationRequestStatus.Open));

    public Task<CancellationRequest?> FindLatestForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Where(r => r.OrderId == orderId).OrderByDescending(r => r.RequestedAt).FirstOrDefault());

    public Task<IReadOnlyList<CancellationRequest>> FindOpenAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>Payments as Orders sees them (ADR 0027): the balance and live payment a test sets.</summary>
internal sealed class FakePayments : IOrderPayments
{
    public OrderPaymentBalance? Balance { get; set; }

    public LiveOrderPayment? Live { get; set; }

    public Task<OrderPaymentBalance?> FindRefundableAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Balance);

    public Task<LiveOrderPayment?> FindLiveAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Live);

    public Task<Result<OrderPaymentResult, OrderPaymentFailure>> AuthorizeAsync(OrderPaymentRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<OrderPaymentResult?> ResumeAsync(Guid orderId, string customerId, string idempotencyKey, string? correlationId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>Orders in memory: the same instances are returned; events are published only by a successful save.</summary>
internal sealed class FakeStore : IOrderStore
{
    private readonly List<IIntegrationEvent> _pending = [];

    public List<Order> Orders { get; } = [];

    public List<IIntegrationEvent> Published { get; } = [];

    public int FailNextSaves { get; set; }

    /// <summary>What another request stored: read instead of any order once a save was lost.</summary>
    public Order? StoredMeanwhile { get; set; }

    private bool _saveLost;

    /// <summary>Successful saves so far.</summary>
    public int Saves { get; private set; }

    /// <summary>Audit entries saved (dropped with a lost save, as in a unit of work).</summary>
    public List<AuditEntry> Audits { get; } = [];

    private readonly List<AuditEntry> _pendingAudits = [];

    public Task<Order?> FindAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Orders.SingleOrDefault(o => o.Id == orderId));

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        if (FailNextSaves > 0)
        {
            FailNextSaves--;
            _saveLost = true;
            _pending.Clear();
            _pendingAudits.Clear();
            return Task.FromResult(false);
        }

        Saves++;
        Published.AddRange(_pending);
        _pending.Clear();
        Audits.AddRange(_pendingAudits);
        _pendingAudits.Clear();
        return Task.FromResult(true);
    }

    public void Publish<TEvent>(TEvent integrationEvent, string? correlationId)
        where TEvent : IIntegrationEvent => _pending.Add(integrationEvent);

    public Task<IReadOnlyList<Guid>> FindTicketingWorkAsync(DateTimeOffset now, DateTimeOffset startedBefore, DateTimeOffset deadlineBefore, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Order?> FindOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken) =>
        Task.FromResult(_saveLost && StoredMeanwhile is { } stored ? stored : Orders.SingleOrDefault(o => o.Id == orderId && o.CustomerId == customerId));

    public Task<Order?> FindByIdempotencyKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Guid?> FindOrderIdBySelectedOfferAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TryAddAsync(Order order, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> IsReleaseRequestPendingAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> FindWithExpiredUnpaidItemsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> FindBookingsToReconcileAsync(DateTimeOffset startedBefore, DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Order>> FindWithItemStatusAsync(OrderItemStatus status, (DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Order>> FindBookedAfterReleaseAsync((DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Audit(AuditEntry entry) => _pendingAudits.Add(entry);
}
