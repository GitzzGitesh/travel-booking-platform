using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Contracts;

namespace TravelBooking.Modules.Orders.Domain;

internal enum RefundCaseStatus
{
    /// <summary>
    /// A flight cancellation sent to the supplier (ADR 0037): the refund is computed once the supplier has cancelled and
    /// stated its refund. It holds the most it can refund meanwhile, with no time limit, and cannot be decided yet.
    /// </summary>
    AwaitingSupplier,

    /// <summary>Waiting for a second person (ADR 0027).</summary>
    PendingApproval,

    /// <summary>Approved: Payments was asked to refund it (outbox).</summary>
    Approved,

    Rejected,

    Refunded,

    /// <summary>The provider could not return the money, or the refund was not possible: a person follows it up.</summary>
    RefundFailed,

    /// <summary>A cancellation with nothing to refund (the supplier refunded nothing, or the fee covers it).</summary>
    NoRefund,
}

internal enum RefundCaseRefusal
{
    SelfApproval,
    AlreadyDecided,
    Expired,

    /// <summary>The supplier has not settled the cancellation, or its refund, yet (ADR 0037).</summary>
    AwaitingSupplier,
}

/// <summary>
/// One refund of an order (ADR 0027): its amount is computed by the server when the case is opened and never exceeds what
/// can still be refunded. It is decided by a different person than the one who opened it (compared by staff id and by
/// workforce account), unless the policy lets it through without a second person. Only then does Payments refund it, once,
/// under the case's id.
/// </summary>
internal sealed class RefundCase
{
    public const int MaxTextLength = 200;
    public const int MaxKeyLength = 100;
    public const int MaxFingerprintLength = 1200;

    /// <summary>A case waits at most this long for approval; after that it can only be rejected (open a new one).</summary>
    public static readonly TimeSpan ApprovalWindow = TimeSpan.FromDays(7);

    private RefundCase()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrderId { get; private set; }

    public Guid PaymentId { get; private set; }

    public RefundCaseKind Kind { get; private set; }

    /// <summary>The cancelled items (comma-separated ids); empty for a goodwill refund.</summary>
    public string ItemIds { get; private set; } = string.Empty;

    public decimal AmountValue { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;

    public Money Amount => new(AmountValue, new CurrencyCode(CurrencyCode));

    /// <summary>What the supplier refunds us for the cancelled items, as its desk stated (null for goodwill).</summary>
    public decimal? SupplierRefundValue { get; private set; }

    public decimal FeeValue { get; private set; }

    public string? SupplierReference { get; private set; }

    public RefundCaseStatus Status { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string RequestedBy { get; private set; } = string.Empty;

    public string RequestedByAccount { get; private set; } = string.Empty;

    public DateTimeOffset RequestedAt { get; private set; }

    public string? DecidedBy { get; private set; }

    public string? DecisionReason { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    /// <summary>The requester's idempotency key: unique per requester, so a repeated request returns this case.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>What was asked for under the key: the same key with other details is refused.</summary>
    public string RequestFingerprint { get; private set; } = string.Empty;

    /// <summary>When its amount was settled (ADR 0037): the approval window runs from then. Null for a case opened ready.</summary>
    public DateTimeOffset? ReadyAt { get; private set; }

    /// <summary>The staff member who recorded the supplier's stated refund (ADR 0037): excluded from approving it.</summary>
    public string? StatedBy { get; private set; }

    public string? StatedByAccount { get; private set; }

    /// <summary>The statement's idempotency key and what it stated: the same key with other details is refused.</summary>
    public string? StatementKey { get; private set; }

    public string? StatementFingerprint { get; private set; }

    /// <summary>When operations were warned that this approved refund is past its target (once).</summary>
    public DateTimeOffset? OverdueAlertedAt { get; private set; }

    public IReadOnlyList<Guid> CancelledItemIds => [.. ItemIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];

    public bool IsOpen => Status is RefundCaseStatus.AwaitingSupplier or RefundCaseStatus.PendingApproval or RefundCaseStatus.Approved;

    /// <summary>When the approval window started: when the amount was settled.</summary>
    public DateTimeOffset WindowStart => ReadyAt ?? RequestedAt;

    /// <summary>
    /// Still holds back money that could otherwise be refunded: approved, waiting for the supplier (no time limit: its
    /// refund is still to come), or waiting for approval within its window.
    /// </summary>
    public bool HoldsRefundable(DateTimeOffset now) =>
        Status is RefundCaseStatus.Approved or RefundCaseStatus.AwaitingSupplier || (Status is RefundCaseStatus.PendingApproval && now - WindowStart <= ApprovalWindow);

    public void MarkOverdueAlerted(DateTimeOffset at) => OverdueAlertedAt ??= at;

    public static RefundCase Open(
        Guid orderId, Guid paymentId, RefundCaseKind kind, IReadOnlyCollection<Guid> itemIds, Money amount, Money? supplierRefund, Money fee,
        string? supplierReference, string reason, string staffId, string account, string idempotencyKey, string fingerprint, DateTimeOffset at) => new()
        {
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            Id = Guid.NewGuid(),
            OrderId = orderId,
            PaymentId = paymentId,
            Kind = kind,
            ItemIds = string.Join(',', itemIds.Select(i => i.ToString("D"))),
            AmountValue = amount.Amount,
            CurrencyCode = amount.Currency.Value,
            SupplierRefundValue = supplierRefund?.Amount,
            FeeValue = fee.Amount,
            SupplierReference = supplierReference,
            Status = amount.Amount > 0 ? RefundCaseStatus.PendingApproval : RefundCaseStatus.NoRefund,
            Reason = reason,
            RequestedBy = staffId,
            RequestedByAccount = account,
            RequestedAt = at,
            SettledAt = amount.Amount > 0 ? null : at,
        };

    /// <summary>
    /// ADR 0037: a flight cancellation sent to the supplier. <paramref name="hold"/> is the most it can refund (what was
    /// paid for the item less our fee; zero when nothing was charged), held until the supplier settles it.
    /// </summary>
    public static RefundCase OpenAwaitingSupplier(
        Guid orderId, Guid paymentId, IReadOnlyCollection<Guid> itemIds, Money hold, Money fee, string reason, string staffId, string account,
        string idempotencyKey, string fingerprint, DateTimeOffset at) => new()
        {
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
            Id = Guid.NewGuid(),
            OrderId = orderId,
            PaymentId = paymentId,
            Kind = RefundCaseKind.Cancellation,
            ItemIds = string.Join(',', itemIds.Select(i => i.ToString("D"))),
            AmountValue = hold.Amount,
            CurrencyCode = hold.Currency.Value,
            FeeValue = fee.Amount,
            Status = RefundCaseStatus.AwaitingSupplier,
            Reason = reason,
            RequestedBy = staffId,
            RequestedByAccount = account,
            RequestedAt = at,
        };

    /// <summary>
    /// ADR 0037: the supplier cancelled and its refund is known: the computed amount (never above the hold), to approve,
    /// or nothing to refund. Recorded by a person from the supplier's statement when <paramref name="statedBy"/> is set.
    /// False when the case is not awaiting the supplier (a repeat changes nothing).
    /// </summary>
    public bool Ready(Money amount, Money? supplierRefund, string? supplierReference, DateTimeOffset at, RefundStatement? statement = null)
    {
        if (Status is not RefundCaseStatus.AwaitingSupplier || amount.Currency.Value != CurrencyCode || amount.Amount < 0 || amount.Amount > AmountValue)
        {
            return false;
        }

        AmountValue = amount.Amount;
        SupplierRefundValue = supplierRefund?.Amount;
        SupplierReference = supplierReference ?? SupplierReference;
        ReadyAt = at;
        Status = amount.Amount > 0 ? RefundCaseStatus.PendingApproval : RefundCaseStatus.NoRefund;
        SettledAt = amount.Amount > 0 ? null : at;
        if (statement is not null)
        {
            StatedBy = statement.StaffId;
            StatedByAccount = statement.Account;
            StatementKey = statement.IdempotencyKey;
            StatementFingerprint = statement.Fingerprint;
        }

        return true;
    }

    /// <summary>ADR 0037: the supplier refused the cancellation and the booking stands: nothing to refund; the case ends rejected by the system.</summary>
    public bool CloseAsRefused(string actor, string reason, DateTimeOffset at)
    {
        if (Status is not RefundCaseStatus.AwaitingSupplier)
        {
            return false;
        }

        AmountValue = 0;
        Decide(RefundCaseStatus.Rejected, actor, reason, at);
        return true;
    }

    /// <summary>The requester, or whoever recorded the supplier's stated refund (ADR 0037): never their own checker.</summary>
    /// <summary>Who opened the case: only they may withdraw it.</summary>
    public bool IsRequester(string staffId, string account) =>
        string.Equals(RequestedBy, staffId, StringComparison.Ordinal) || string.Equals(RequestedByAccount, account, StringComparison.OrdinalIgnoreCase);

    /// <summary>Who made the amount: the requester, or whoever recorded the supplier's refund (ADR 0037). Neither approves it.</summary>
    public bool IsMaker(string staffId, string account) =>
        IsRequester(staffId, account)
        || (StatedBy is not null && string.Equals(StatedBy, staffId, StringComparison.Ordinal))
        || (StatedByAccount is not null && string.Equals(StatedByAccount, account, StringComparison.OrdinalIgnoreCase));

    /// <summary>A different person approves, within the window. Null on success.</summary>
    public RefundCaseRefusal? Approve(string staffId, string account, string reason, DateTimeOffset at)
    {
        if (Status is RefundCaseStatus.AwaitingSupplier)
        {
            return RefundCaseRefusal.AwaitingSupplier;
        }

        if (Status is not RefundCaseStatus.PendingApproval)
        {
            return RefundCaseRefusal.AlreadyDecided;
        }

        if (IsMaker(staffId, account))
        {
            return RefundCaseRefusal.SelfApproval;
        }

        if (at - WindowStart > ApprovalWindow)
        {
            return RefundCaseRefusal.Expired;
        }

        Decide(RefundCaseStatus.Approved, staffId, reason, at);
        return null;
    }

    /// <summary>A checker rejects it, or its requester withdraws it. Null on success.</summary>
    public RefundCaseRefusal? Reject(string staffId, string reason, DateTimeOffset at)
    {
        if (Status is RefundCaseStatus.AwaitingSupplier)
        {
            return RefundCaseRefusal.AwaitingSupplier;
        }

        if (Status is not RefundCaseStatus.PendingApproval)
        {
            return RefundCaseRefusal.AlreadyDecided;
        }

        Decide(RefundCaseStatus.Rejected, staffId, reason, at);
        return null;
    }

    /// <summary>Payments' final outcome; true when it changed the case (a redelivered outcome changes nothing).</summary>
    public bool Settle(bool refunded, DateTimeOffset at)
    {
        if (Status is not RefundCaseStatus.Approved)
        {
            return false;
        }

        Status = refunded ? RefundCaseStatus.Refunded : RefundCaseStatus.RefundFailed;
        SettledAt = at;
        return true;
    }

    private void Decide(RefundCaseStatus status, string staffId, string reason, DateTimeOffset at)
    {
        Status = status;
        DecidedBy = staffId;
        DecisionReason = reason;
        DecidedAt = at;
    }
}

/// <summary>Who recorded a supplier's stated refund (ADR 0037), under which idempotency key, and what they stated.</summary>
internal sealed record RefundStatement(string StaffId, string Account, string IdempotencyKey, string Fingerprint);
