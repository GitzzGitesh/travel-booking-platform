using System.Globalization;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Pricing.Domain;

internal enum PromoProduct
{
    Any,
    Flight,
    Hotel,
}

internal enum PromoDiscountKind
{
    Percent,
    Fixed,
}

internal enum PromoCodeStatus
{
    Proposed,
    Active,
    Rejected,
    Withdrawn,

    /// <summary>Not decided within the approval window.</summary>
    Lapsed,
    Retired,
}

internal enum PromoCodeError
{
    /// <summary>The transition is not allowed from the code's status.</summary>
    IllegalState,
    SelfApproval,
    WithdrawalOnly,
    Expired,
}

/// <summary>What a promo code gives and to whom (ADR 0054). Fixed once proposed: another offer is another code.</summary>
internal sealed record PromoTerms
{
    public const decimal MaxAmount = 10_000m;
    public const int MaxUsesLimit = 1_000_000;

    private PromoTerms(PromoProduct product, CurrencyCode currency, PromoDiscountKind kind, decimal value, decimal? maxDiscount, decimal? minimumSpend,
        DateTimeOffset validFrom, DateTimeOffset validUntil, int maxUses, int maxUsesPerCustomer)
    {
        Product = product;
        Currency = currency;
        Kind = kind;
        Value = value;
        MaxDiscount = maxDiscount;
        MinimumSpend = minimumSpend;
        ValidFrom = validFrom;
        ValidUntil = validUntil;
        MaxUses = maxUses;
        MaxUsesPerCustomer = maxUsesPerCustomer;
    }

    public PromoProduct Product { get; }

    public CurrencyCode Currency { get; }

    public PromoDiscountKind Kind { get; }

    /// <summary>A percent of the customer total, or an amount in <see cref="Currency"/>.</summary>
    public decimal Value { get; }

    /// <summary>The most a percent discount gives; null for no cap, and always for a fixed amount.</summary>
    public decimal? MaxDiscount { get; }

    public decimal? MinimumSpend { get; }

    public DateTimeOffset ValidFrom { get; }

    public DateTimeOffset ValidUntil { get; }

    public int MaxUses { get; }

    public int MaxUsesPerCustomer { get; }

    /// <summary>The terms, or null when any is out of range (amounts are in the currency's minor units).</summary>
    public static PromoTerms? Create(PromoProduct product, string currency, PromoDiscountKind kind, decimal value, decimal? maxDiscount, decimal? minimumSpend,
        DateTimeOffset validFrom, DateTimeOffset validUntil, int maxUses, int maxUsesPerCustomer)
    {
        if (!Enum.IsDefined(product) || !Enum.IsDefined(kind) || !CurrencyCode.IsValid(currency))
        {
            return null;
        }

        var code = new CurrencyCode(currency);
        bool IsAmount(decimal amount) => amount is > 0 and <= MaxAmount && new Money(amount, code).IsInMinorUnits();
        var valueIsValid = kind is PromoDiscountKind.Percent
            ? value is >= 0.01m and <= 99.99m && decimal.Round(value, 2) == value && (maxDiscount is not { } cap || IsAmount(cap))
            : IsAmount(value) && maxDiscount is null;
        return valueIsValid && (minimumSpend is not { } minimum || IsAmount(minimum)) && validFrom < validUntil
            && maxUses is >= 1 and <= MaxUsesLimit && maxUsesPerCustomer >= 1 && maxUsesPerCustomer <= maxUses
            ? new(product, code, kind, value, maxDiscount, minimumSpend, validFrom.ToUniversalTime(), validUntil.ToUniversalTime(), maxUses, maxUsesPerCustomer)
            : null;
    }

    /// <summary>Normalised (the same terms always read the same): for the audit and the idempotency fingerprint.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Product} {Currency.Value} {Kind} {Value:0.####} cap:{MaxDiscount:0.####} min:{MinimumSpend:0.####} {ValidFrom:O}..{ValidUntil:O} uses:{MaxUses} per-customer:{MaxUsesPerCustomer}");
}

/// <summary>The one computation of a discount (ADR 0054): pure, rounded once (half away from zero, ADR 0010).</summary>
internal static class PromoCalculator
{
    /// <param name="customerTotal">The customer total without the code: prepaid amounts only, never one payable at the property.</param>
    public static Result<Money, PromoRejection> Discount(PromoTerms terms, PricingProduct product, Money customerTotal)
    {
        PromoRejection? refused =
            !(terms.Product is PromoProduct.Any || terms.Product == (product is PricingProduct.Flight ? PromoProduct.Flight : PromoProduct.Hotel)) ? PromoRejection.ProductNotCovered
            : terms.Currency != customerTotal.Currency ? PromoRejection.CurrencyNotCovered // never converted (Q5)
            : terms.MinimumSpend is { } minimum && customerTotal.Amount < minimum ? PromoRejection.MinimumSpendNotMet
            : null;
        if (refused is { } rejection)
        {
            return Result<Money, PromoRejection>.Failure(rejection);
        }

        var amount = terms.Kind is PromoDiscountKind.Percent ? customerTotal.Amount * terms.Value / 100m : terms.Value;
        var discount = new Money(terms.MaxDiscount is { } cap ? Math.Min(amount, cap) : amount, customerTotal.Currency).RoundToMinorUnits();
        return discount.Amount >= customerTotal.Amount ? Result<Money, PromoRejection>.Failure(PromoRejection.CoversWholePrice)
            : discount.Amount <= 0 ? Result<Money, PromoRejection>.Failure(PromoRejection.MinimumSpendNotMet) // rounds to nothing: too small a price
            : Result<Money, PromoRejection>.Success(discount);
    }
}

/// <summary>
/// A promo code (ADR 0054): proposed by one staff member, live only once another approves it, with terms that never
/// change. Each held or redeemed use is counted in <see cref="UsesHeld"/>; the rowversion makes parallel uses take turns,
/// so neither limit can be passed.
/// </summary>
internal sealed class PromoCode
{
    public const int MinCodeLength = 4;
    public const int MaxCodeLength = 20;
    public static readonly TimeSpan ApprovalWindow = PricingChange.ApprovalWindow;

    private PromoCode()
    {
    }

    public Guid Id { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public PromoProduct Product { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;

    public PromoDiscountKind Kind { get; private set; }

    public decimal Value { get; private set; }

    public decimal? MaxDiscount { get; private set; }

    public decimal? MinimumSpend { get; private set; }

    public DateTimeOffset ValidFrom { get; private set; }

    public DateTimeOffset ValidUntil { get; private set; }

    public int MaxUses { get; private set; }

    public int MaxUsesPerCustomer { get; private set; }

    /// <summary>
    /// Shown to customers in the coupon list on their booking (ADR 0054, ADR 0058). Off unless the proposer says so: a code made for one
    /// partner or one customer stays unknown to everyone else.
    /// </summary>
    public bool Listed { get; private set; }

    /// <summary>Uses reserved or redeemed now (released ones are given back).</summary>
    public int UsesHeld { get; private set; }

    public PromoCodeStatus Status { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string ProposedBy { get; private set; } = string.Empty;

    /// <summary>The proposer's own workforce account: maker-checker compares staff id and account.</summary>
    public string ProposedByObjectId { get; private set; } = string.Empty;

    public DateTimeOffset ProposedAt { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public string RequestFingerprint { get; private set; } = string.Empty;

    public string? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecisionReason { get; private set; }

    public string? RetiredBy { get; private set; }

    public DateTimeOffset? RetiredAt { get; private set; }

    /// <summary>Incremented by every change, so the rowversion check always runs.</summary>
    public int Revision { get; private set; }

    public PromoTerms Terms => PromoTerms.Create(Product, CurrencyCode, Kind, Value, MaxDiscount, MinimumSpend, ValidFrom, ValidUntil, MaxUses, MaxUsesPerCustomer)
        ?? throw new InvalidOperationException($"Promo code {Id} has terms out of range.");

    /// <summary>The code as stored: trimmed, upper case, 4 to 20 of A-Z, 0-9 and '-'; null when it cannot be one.</summary>
    public static string? Normalise(string? code)
    {
        var text = code?.Trim().ToUpperInvariant();
        return text is { Length: >= MinCodeLength and <= MaxCodeLength } && text.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-') ? text : null;
    }

    public static PromoCode Propose(string code, PromoTerms terms, string reason, string staffId, string objectId, string idempotencyKey, string fingerprint, DateTimeOffset at,
        bool listed = false) => new()
        {
            Id = Guid.NewGuid(),
            Code = code,
            Product = terms.Product,
            CurrencyCode = terms.Currency.Value,
            Kind = terms.Kind,
            Value = terms.Value,
            MaxDiscount = terms.MaxDiscount,
            MinimumSpend = terms.MinimumSpend,
            ValidFrom = terms.ValidFrom,
            ValidUntil = terms.ValidUntil,
            MaxUses = terms.MaxUses,
            MaxUsesPerCustomer = terms.MaxUsesPerCustomer,
            Listed = listed,
            Status = PromoCodeStatus.Proposed,
            Reason = reason,
            ProposedBy = staffId,
            ProposedByObjectId = objectId,
            ProposedAt = at,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
        };

    public bool IsPastApprovalWindow(DateTimeOffset at) => at - ProposedAt > ApprovalWindow;

    /// <summary>A different staff member (by staff id and by workforce account) makes the code live, within the approval window.</summary>
    public Result<PromoCodeStatus, PromoCodeError> Approve(string staffId, string objectId, string reason, DateTimeOffset at) =>
        Status is not PromoCodeStatus.Proposed ? Failure(PromoCodeError.IllegalState)
        : IsProposer(staffId, objectId) ? Failure(PromoCodeError.SelfApproval)
        : IsPastApprovalWindow(at) ? Failure(PromoCodeError.Expired)
        : Decide(PromoCodeStatus.Active, staffId, reason, at);

    public Result<PromoCodeStatus, PromoCodeError> Reject(string staffId, string objectId, string reason, DateTimeOffset at) =>
        Status is not PromoCodeStatus.Proposed ? Failure(PromoCodeError.IllegalState)
        : IsProposer(staffId, objectId) ? Failure(PromoCodeError.SelfApproval)
        : Decide(PromoCodeStatus.Rejected, staffId, reason, at);

    /// <summary>Only the proposer withdraws their own proposal.</summary>
    public Result<PromoCodeStatus, PromoCodeError> Withdraw(string staffId, string reason, DateTimeOffset at) =>
        Status is not PromoCodeStatus.Proposed ? Failure(PromoCodeError.IllegalState)
        : string.Equals(staffId, ProposedBy, StringComparison.Ordinal) ? Decide(PromoCodeStatus.Withdrawn, staffId, reason, at)
        : Failure(PromoCodeError.WithdrawalOnly);

    /// <summary>The system lapses a proposal past its approval window (when the same code is proposed again).</summary>
    public Result<PromoCodeStatus, PromoCodeError> Lapse(DateTimeOffset at) =>
        Status is PromoCodeStatus.Proposed && IsPastApprovalWindow(at)
            ? Decide(PromoCodeStatus.Lapsed, "system", "approval window passed", at)
            : Failure(PromoCodeError.IllegalState);

    /// <summary>Ends a live code for new orders. Uses already held keep their discount (ADR 0054).</summary>
    public Result<PromoCodeStatus, PromoCodeError> Retire(string staffId, DateTimeOffset at)
    {
        if (Status is not PromoCodeStatus.Active)
        {
            return Failure(PromoCodeError.IllegalState);
        }

        Status = PromoCodeStatus.Retired;
        RetiredBy = staffId;
        RetiredAt = at;
        Revision++;
        return Result<PromoCodeStatus, PromoCodeError>.Success(Status);
    }

    /// <summary>Whether a new order may take a use now: live, inside its dates, and not fully used.</summary>
    public bool IsOpen(DateTimeOffset at) => Status is PromoCodeStatus.Active && at >= ValidFrom && at < ValidUntil && UsesHeld < MaxUses;

    internal void HoldUse()
    {
        UsesHeld++;
        Revision++;
    }

    internal void ReturnUse()
    {
        if (UsesHeld == 0)
        {
            throw new InvalidOperationException($"Promo code {Id} has no use to return.");
        }

        UsesHeld--;
        Revision++;
    }

    private bool IsProposer(string staffId, string objectId) =>
        string.Equals(staffId, ProposedBy, StringComparison.Ordinal) || string.Equals(objectId, ProposedByObjectId, StringComparison.OrdinalIgnoreCase);

    private Result<PromoCodeStatus, PromoCodeError> Decide(PromoCodeStatus status, string staffId, string reason, DateTimeOffset at)
    {
        Status = status;
        DecidedBy = staffId;
        DecidedAt = at;
        DecisionReason = reason;
        Revision++;
        return Result<PromoCodeStatus, PromoCodeError>.Success(status);
    }

    private static Result<PromoCodeStatus, PromoCodeError> Failure(PromoCodeError error) => Result<PromoCodeStatus, PromoCodeError>.Failure(error);
}

internal enum PromoRedemptionStatus
{
    /// <summary>Held for an order that is not settled yet.</summary>
    Reserved,

    /// <summary>The order was booked and charged with the discount.</summary>
    Redeemed,

    /// <summary>Given back: the code was removed, or the order ended without a booking.</summary>
    Released,
}

/// <summary>
/// One order's use of a promo code (ADR 0054). Every method takes the code it counts against and keeps its
/// <see cref="PromoCode.UsesHeld"/> in step, in the same save. At most one per order is not released (unique index).
/// </summary>
internal sealed class PromoRedemption
{
    private PromoRedemption()
    {
    }

    public Guid Id { get; private set; }

    public Guid PromoCodeId { get; private set; }

    public Guid OrderId { get; private set; }

    /// <summary>Our internal customer id (never the identity provider's subject), for the limit per customer.</summary>
    public string CustomerId { get; private set; } = string.Empty;

    /// <summary>The order's revision when the use was last asked for: a removal of an older revision is stale.</summary>
    public int OrderRevision { get; private set; }

    public decimal DiscountAmount { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;

    public PromoRedemptionStatus Status { get; private set; }

    public DateTimeOffset ReservedAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public static PromoRedemption Reserve(PromoCode code, Guid orderId, int orderRevision, string customerId, Money discount, DateTimeOffset at)
    {
        code.HoldUse();
        return new()
        {
            Id = Guid.NewGuid(),
            PromoCodeId = code.Id,
            OrderId = orderId,
            OrderRevision = orderRevision,
            CustomerId = customerId,
            DiscountAmount = discount.Amount,
            CurrencyCode = discount.Currency.Value,
            Status = PromoRedemptionStatus.Reserved,
            ReservedAt = at,
        };
    }

    /// <summary>The same order again: the discount for its total now, from the same code or from another in its place.</summary>
    public void Requote(PromoCode current, PromoCode wanted, int orderRevision, Money discount)
    {
        if (Status is not PromoRedemptionStatus.Reserved || current.Id != PromoCodeId)
        {
            throw new InvalidOperationException($"Promo redemption {Id} is {Status} and cannot be changed.");
        }

        if (wanted.Id != current.Id)
        {
            current.ReturnUse();
            wanted.HoldUse();
            PromoCodeId = wanted.Id;
        }

        OrderRevision = Math.Max(OrderRevision, orderRevision);
        DiscountAmount = discount.Amount;
        CurrencyCode = discount.Currency.Value;
    }

    /// <summary>Reserved → Released; false (nothing changes) from any other status.</summary>
    public bool Release(PromoCode code, DateTimeOffset at)
    {
        if (Status is not PromoRedemptionStatus.Reserved)
        {
            return false;
        }

        code.ReturnUse();
        Status = PromoRedemptionStatus.Released;
        SettledAt = at;
        return true;
    }

    /// <summary>
    /// Reserved → Redeemed. Released → Redeemed too, counting the use again: a settlement that names it comes after the
    /// release only for a booking found and accepted late (ADR 0040), and the discount was really given. False when redeemed.
    /// </summary>
    public bool Redeem(PromoCode code, DateTimeOffset at)
    {
        if (Status is PromoRedemptionStatus.Redeemed)
        {
            return false;
        }

        if (Status is PromoRedemptionStatus.Released)
        {
            code.HoldUse();
        }

        Status = PromoRedemptionStatus.Redeemed;
        SettledAt = at;
        return true;
    }
}
