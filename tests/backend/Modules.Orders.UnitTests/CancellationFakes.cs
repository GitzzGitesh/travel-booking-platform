using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;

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
