using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Orders.Domain;

/// <summary>
/// What an order item books (ADR 0030 §6). One item lifecycle for every product: only the module that books it
/// (Flights or Hotels, through its Contracts) and the confirmation documents differ (tickets for a flight; none tracked
/// for a hotel, whose confirmation number is the voucher reference).
/// </summary>
internal enum OrderProduct
{
    Flight,
    Hotel,
}

/// <summary>
/// The flight order item lifecycle (booking-lifecycle.md, ADR 0005), up to the booking outcome. Fulfilment and
/// cancellation states come with their stories. Draft is transient: an item is only created from a selection Flights has
/// already revalidated, so price changes and expiry before ordering are handled there (F-01, F-02).
/// </summary>
internal enum OrderItemStatus
{
    Draft,
    AwaitingPayment,
    Abandoned,
    Booking,
    PendingConfirmation,
    ManualReview,
    Confirmed,
    Failed,

    /// <summary>A confirmed booking cancelled at the supplier after the charge (ADR 0027): any refund follows its refund case.</summary>
    Cancelled,

    /// <summary>A booked flight whose tickets were asked for (ADR 0036): saved before the issue call, so it is sent at most once.</summary>
    Ticketing,

    /// <summary>A flight whose tickets are issued (ADR 0036): only now is it charged.</summary>
    Fulfilled,

    /// <summary>A booked flight whose tickets were definitely not issued (ADR 0036): never charged; its booking is cancelled at the supplier.</summary>
    FulfilmentFailed,

    /// <summary>
    /// A booked flight whose cancellation staff sent to the supplier (ADR 0037): saved before the call, so it is sent at
    /// most once; settled by the supplier's answer or a lookup by our reference. The booking still stands meanwhile.
    /// </summary>
    CancellationPending,
}

/// <summary>Whether the supplier has issued the tickets for a confirmed item.</summary>
internal enum TicketingStatus
{
    Pending,
    Issued,
}

/// <summary>What the order's payment is to become once its bookings are settled (ADR 0005: authorize → book → capture).</summary>
internal abstract record PaymentSettlement(Guid PaymentId)
{
    /// <summary>Charge the confirmed items' agreed prices (a partial capture releases the rest).</summary>
    internal sealed record Capture(Guid PaymentId, Money Amount) : PaymentSettlement(PaymentId);

    /// <summary>Nothing was booked: release the hold (invariant 4: only once the booking is known not to exist).</summary>
    internal sealed record Release(Guid PaymentId) : PaymentSettlement(PaymentId);
}

/// <summary>Derived from the items, never stored or set directly (booking-lifecycle.md).</summary>
internal enum OrderStatus
{
    Draft,
    AwaitingPayment,
    Pending,
    Confirmed,
    PartiallyConfirmed,
    Failed,
    Abandoned,

    /// <summary>Every booked item was cancelled at the supplier afterwards (ADR 0027).</summary>
    Cancelled,
}

/// <summary>Who changed what, and when: recorded on every transition, with the request's correlation id.</summary>
internal sealed record TransitionContext(DateTimeOffset At, string Actor, string? CorrelationId = null);

/// <summary>
/// What the item needs from its travellers (Q9), snapshotted from Flights: the passenger mix, whether the supplier
/// requires travel documents, and the last travel date that dates their personal data's retention.
/// </summary>
internal sealed record TravellerNeeds(int Adults, int Children, int Infants, bool DocumentsRequired, DateOnly LastTravelDate)
{
    public bool IsKnown => Adults > 0;
}

/// <summary>
/// A hotel rate's cancellation terms as the customer agreed to them (ADR 0030 §7), snapshotted on the order item when it
/// is created and when it is paid: the refund on cancellation follows them, whatever the supplier's selection says later.
/// The penalty is in the item's currency.
/// </summary>
internal sealed record CancellationTerms(bool Refundable, DateTimeOffset? FreeUntil, decimal? PenaltyAmount)
{
    public static CancellationTerms NonRefundable { get; } = new(false, null, null);

    /// <summary>
    /// What the terms refund of <paramref name="paid"/> when the customer asked at <paramref name="askedAt"/>: all of it
    /// before the deadline; after it, the price less the penalty (the whole price when none is stated); nothing for a
    /// non-refundable rate. Never negative, never more than was paid.
    /// </summary>
    public decimal RefundOf(decimal paid, DateTimeOffset askedAt) =>
        !Refundable || FreeUntil is not { } deadline ? 0
        : askedAt < deadline ? paid
        : Math.Max(0, paid - Math.Min(paid, PenaltyAmount ?? paid));

    public string Describe(string currency) =>
        !Refundable || FreeUntil is null ? "non-refundable"
        : $"free cancellation until {FreeUntil:O}, then {(PenaltyAmount is { } p ? $"a {p} {currency} charge" : "no refund")}";
}

/// <summary>The customer's consent to a changed price (F-01), snapshotted from Flights when the order is created.</summary>
internal sealed record PriceConsent(Guid AcceptedPriceQuoteId, DateTimeOffset AcceptedAt);

internal abstract record OrderTransitionError
{
    private OrderTransitionError()
    {
    }

    internal sealed record ItemNotFound(Guid ItemId) : OrderTransitionError;

    internal sealed record Illegal(OrderItemStatus From, OrderItemStatus To) : OrderTransitionError;

    internal sealed record MissingReference(string Name) : OrderTransitionError;

    /// <summary>The transition already happened with a different reference: a conflicting event, not a replay.</summary>
    internal sealed record ConflictingReference(string Name) : OrderTransitionError;

    /// <summary>F-02: the supplier's offer for this item has expired; it cannot be booked.</summary>
    internal sealed record OfferExpired(Guid ItemId) : OrderTransitionError;

    /// <summary>F-01: a different price without new consent evidence (or in another currency) is never adopted.</summary>
    internal sealed record PriceNotAccepted(Guid ItemId) : OrderTransitionError;

    /// <summary>ADR 0040: a booking found after the payment hold was released is never confirmed (nothing can be charged for it).</summary>
    internal sealed record HoldReleased(Guid ItemId) : OrderTransitionError;
}

/// <summary>
/// The customer's checkout (ADR 0005): order items with their own lifecycles, one payment for the order, and an
/// append-only timeline. The only way to change an item's status is a method here, and every change appends a timeline
/// entry. Re-applying a transition that already happened is a no-op (booking-lifecycle.md, invariant 6).
/// </summary>
internal sealed class Order
{
    private readonly List<OrderItem> _items = [];
    private readonly List<OrderTimelineEntry> _timeline = [];

    private Order()
    {
    }

    public Guid Id { get; private set; }

    public const int MaxCustomerIdLength = 128;

    /// <summary>
    /// The signed-in customer who owns the order (Q8: sign-in is required before booking): the identity provider's
    /// opaque subject id. Every read and change is scoped to it (no IDOR).
    /// </summary>
    public string CustomerId { get; private set; } = string.Empty;

    /// <summary>The creating request's idempotency key: unique per customer, so a replay returns this order (booking rules).</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Incremented by every change, so the order row is always rewritten and its rowversion guards item changes too
    /// (a timestamp alone can repeat, and then no concurrency check would run).
    /// </summary>
    public int Revision { get; private set; }

    /// <summary>The payment authorization for the whole order (ADR 0005: payments attach to the Order).</summary>
    public string? PaymentAuthorizationId { get; private set; }

    /// <summary>When the charge (or, with nothing booked, the release) of the payment was requested: once per order.</summary>
    public DateTimeOffset? PaymentSettlementRequestedAt { get; private set; }

    public IReadOnlyList<OrderItem> Items => _items;

    public IReadOnlyList<OrderTimelineEntry> Timeline => _timeline;

    public Money Total => _items.Select(i => i.AgreedPrice).Aggregate((sum, price) => sum + price);

    public OrderStatus Status => Derive([.. _items.Select(Effective)]);

    /// <summary>
    /// An order for one confirmed flight selection. The price is the one Flights confirmed with the supplier and the
    /// customer agreed to, with the consent evidence when that price was an accepted change; the item is ready for
    /// payment (Draft → AwaitingPayment, both on the timeline).
    /// </summary>
    public static Order CreateForFlight(
        string customerId,
        string idempotencyKey, Guid selectedOfferId, ItemPrice price, DateTimeOffset offerExpiresAt, PriceConsent? consent, TransitionContext context,
        TravellerNeeds? needs = null) =>
        Create(OrderProduct.Flight, customerId, idempotencyKey, selectedOfferId, price, offerExpiresAt, consent, context, needs);

    /// <summary>An order for one confirmed hotel selection (ADR 0030): the same rules as <see cref="CreateForFlight"/>.</summary>
    public static Order CreateForHotel(
        string customerId,
        string idempotencyKey, Guid selectedOfferId, ItemPrice price, DateTimeOffset offerExpiresAt, PriceConsent? consent, TransitionContext context,
        TravellerNeeds needs, CancellationTerms terms)
    {
        var order = Create(OrderProduct.Hotel, customerId, idempotencyKey, selectedOfferId, price, offerExpiresAt, consent, context, needs);
        order._items[0].SetCancellationTerms(terms);
        return order;
    }

    private static Order Create(
        OrderProduct product,
        string customerId,
        string idempotencyKey, Guid selectedOfferId, ItemPrice price, DateTimeOffset offerExpiresAt, PriceConsent? consent, TransitionContext context,
        TravellerNeeds? needs)
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CustomerId = IsValidCustomerId(customerId) ? customerId : throw new ArgumentException("A customer id is required.", nameof(customerId)),
            IdempotencyKey = idempotencyKey,
            CreatedAt = context.At,
            UpdatedAt = context.At,
        };
        var item = new OrderItem(Guid.NewGuid(), selectedOfferId, price, offerExpiresAt, consent, product);
        if (needs is not null)
        {
            item.SetTravellerNeeds(needs);
        }

        order._items.Add(item);
        var selection = product is OrderProduct.Hotel ? "hotel" : "flight";
        // The price's make-up is on the timeline, which only staff see (ADR 0038: the net price and the markup are Internal).
        var reason = consent is null
            ? $"Order created from a confirmed {selection} selection. Priced: {price.Describe()}"
            : $"Order created from a confirmed {selection} selection at an accepted changed price (quote {consent.AcceptedPriceQuoteId}, accepted {consent.AcceptedAt:O}). Priced: {price.Describe()}";
        order.Record(item, null, reason, context, providerReference: null);
        order.Move(item, OrderItemStatus.AwaitingPayment, "Price confirmed with the supplier", context, providerReference: null);
        return order;
    }

    /// <summary>
    /// The checkout ended with NO payment authorization outstanding: the offer expired, or the customer gave up. A card
    /// decline is not this: the item stays AwaitingPayment for another attempt (F-20); and an authorization with an
    /// unknown outcome (timeout) is resolved on the payment side before anything is abandoned.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> Abandon(Guid itemId, string reason, TransitionContext context) =>
        Transition(itemId, OrderItemStatus.Abandoned, reason, context, providerReference: null, OrderItemStatus.AwaitingPayment);

    /// <summary>
    /// Adopts an item's terms from a fresh supplier revalidation, right before payment: the offer's new expiry and, when
    /// the customer accepted a changed price in Flights (F-01), that price with its consent evidence. A different price
    /// without a newly accepted quote is refused: any part of it (the supplier's price, our markup or our fee, F-05), even
    /// with the same total. Only while the item awaits payment; a price change is on the timeline.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> RefreshOffer(
        Guid itemId, ItemPrice price, DateTimeOffset offerExpiresAt, PriceConsent? consent, TransitionContext context, bool? documentsRequired = null,
        CancellationTerms? terms = null)
    {
        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        if (item.Status is not OrderItemStatus.AwaitingPayment)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.AwaitingPayment));
        }

        // The supplier may state (or drop) a document requirement at a later revalidation: the latest one applies (Q9).
        if (documentsRequired is { } required && item.TravellerNeeds is { } needs && needs.DocumentsRequired != required)
        {
            item.SetTravellerNeeds(needs with { DocumentsRequired = required });
            Record(item, item.Status, required ? "The supplier now requires travel documents" : "The supplier no longer requires travel documents", context, providerReference: null);
        }

        var repriced = !price.SameAmountsAs(item.Price);
        if (repriced && (price.Currency != item.AgreedPrice.Currency || consent is null || consent.AcceptedPriceQuoteId == item.AcceptedPriceQuoteId))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.PriceNotAccepted(itemId));
        }

        // A hotel's terms as agreed right before payment (the supplier's selection is Confirmed only once the customer
        // accepted any change, F-53): what a cancellation is refunded by.
        if (terms is not null && item.Product is OrderProduct.Hotel && terms != item.CancellationTerms)
        {
            if (consent is null || (!repriced && consent.AcceptedPriceQuoteId == item.AcceptedPriceQuoteId))
            {
                return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.PriceNotAccepted(itemId));
            }

            item.SetCancellationTerms(terms);
            if (!repriced)
            {
                item.RecordConsent(consent); // a repricing records it below
            }

            Record(item, item.Status,
                $"Cancellation terms now {terms.Describe(item.AgreedPrice.Currency.Value)} (quote {consent.AcceptedPriceQuoteId}, accepted {consent.AcceptedAt:O})",
                context, providerReference: null);
        }

        if (!repriced && offerExpiresAt == item.OfferExpiresAt)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Success(item.Status); // nothing new
        }

        // A promo code's discount stays on the new price until checkout has it computed again (ADR 0054); one that would
        // cover the new price cannot.
        var voided = repriced && item.PromoCode is not null && item.Discount.Amount >= price.Total.Amount ? item.PromoCode : null;
        if (repriced && voided is null)
        {
            price = price.WithDiscount(item.Discount);
        }

        item.RefreshTerms(offerExpiresAt, repriced ? price : null, repriced ? consent : null);
        if (repriced)
        {
            Record(item, item.Status,
                $"Agreed price changed to {price.Total.Amount} {price.Currency.Value} (quote {consent!.AcceptedPriceQuoteId}, accepted {consent.AcceptedAt:O}). Priced: {price.Describe()}"
                + (voided is null ? string.Empty : $". Promo code {voided} taken off"),
                context, providerReference: null);
        }
        else
        {
            UpdatedAt = context.At;
            Revision++;
        }

        return Result<OrderItemStatus, OrderTransitionError>.Success(item.Status);
    }

    /// <summary>
    /// Puts a promo code's discount on an item (ADR 0054), in place of any it has: computed by Pricing for this item's price
    /// now, never by the client. Only while the item awaits payment and no payment is authorized: the amount held is the
    /// total. On the timeline; the same discount again is a no-op.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> ApplyDiscount(Guid itemId, string promoCode, Guid redemptionId, Money discount, TransitionContext context)
    {
        if (Repriceable(itemId, out var item) is { } refused)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(refused);
        }

        if (item!.PromoCode == promoCode && item.PromoRedemptionId == redemptionId && item.Discount == discount)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Success(item.Status);
        }

        item.SetDiscount(promoCode, redemptionId, discount);
        Record(item, item.Status, $"Promo code {promoCode} applied. Priced: {item.Price.Describe()}", context, providerReference: null);
        return Result<OrderItemStatus, OrderTransitionError>.Success(item.Status);
    }

    /// <summary>Takes the promo code off an item, under the same conditions; a no-op without one.</summary>
    public Result<OrderItemStatus, OrderTransitionError> RemoveDiscount(Guid itemId, string reason, TransitionContext context)
    {
        if (Repriceable(itemId, out var item) is { } refused)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(refused);
        }

        if (item!.PromoCode is { } promoCode)
        {
            item.ClearDiscount();
            Record(item, item.Status, $"Promo code {promoCode} taken off: {reason}. Priced: {item.Price.Describe()}", context, providerReference: null);
        }

        return Result<OrderItemStatus, OrderTransitionError>.Success(item.Status);
    }

    private OrderTransitionError? Repriceable(Guid itemId, out OrderItem? item)
    {
        item = Find(itemId);
        return item is null ? new OrderTransitionError.ItemNotFound(itemId)
            : item.Status is not OrderItemStatus.AwaitingPayment || PaymentAuthorizationId is not null ? new OrderTransitionError.Illegal(item.Status, OrderItemStatus.AwaitingPayment)
            : null;
    }

    /// <summary>
    /// The order's payment is authorized, so the supplier bookings may start (authorize → book → capture): every item
    /// awaiting payment moves to Booking, all or none. There is no path to Booking without the authorization, and none
    /// for an item whose supplier offer has expired (F-02).
    /// </summary>
    public Result<OrderStatus, OrderTransitionError> StartBooking(string paymentAuthorizationId, TransitionContext context)
    {
        if (string.IsNullOrWhiteSpace(paymentAuthorizationId))
        {
            return Result<OrderStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(paymentAuthorizationId)));
        }

        if (PaymentAuthorizationId is { } existing)
        {
            return existing == paymentAuthorizationId
                ? Result<OrderStatus, OrderTransitionError>.Success(Status) // already applied: a no-op
                : Result<OrderStatus, OrderTransitionError>.Failure(new OrderTransitionError.ConflictingReference(nameof(paymentAuthorizationId)));
        }

        if (_items.FirstOrDefault(i => i.Status is not OrderItemStatus.AwaitingPayment) is { } notReady)
        {
            return Result<OrderStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(notReady.Status, OrderItemStatus.Booking));
        }

        if (_items.FirstOrDefault(i => i.OfferExpiresAt <= context.At) is { } expired)
        {
            return Result<OrderStatus, OrderTransitionError>.Failure(new OrderTransitionError.OfferExpired(expired.Id));
        }

        PaymentAuthorizationId = paymentAuthorizationId;
        foreach (var item in _items)
        {
            item.StartBooking(context.At);
            Move(item, OrderItemStatus.Booking, "Payment authorized; booking with the supplier", context, paymentAuthorizationId);
        }

        return Result<OrderStatus, OrderTransitionError>.Success(Status);
    }

    /// <summary>
    /// Records on the timeline that a payment authorization exists that this order will not book on (its offer expired,
    /// or the held amount is not the order's total): the hold must be released (payment-lifecycle.md). No status changes.
    /// Idempotent per authorization.
    /// </summary>
    /// <returns>True if this call added the note (the caller then asks Payments to release the hold); false if it was there.</returns>
    public bool NoteUnusedPaymentHold(string paymentAuthorizationId, string reason, TransitionContext context)
    {
        if (_timeline.Any(e => e.ProviderReference == paymentAuthorizationId))
        {
            return false;
        }

        foreach (var item in _items)
        {
            Record(item, item.Status, $"Payment not used: {reason}. The hold must be released", context, paymentAuthorizationId);
        }

        return true;
    }

    /// <summary>
    /// Abandons every item still awaiting payment whose supplier offer has expired (F-02). The caller first makes sure no
    /// payment attempt for the order still holds, or may hold, funds. Returns how many items it abandoned; none again on a
    /// repeat.
    /// </summary>
    public int AbandonExpired(TransitionContext context)
    {
        var expired = _items.Where(i => i.Status is OrderItemStatus.AwaitingPayment && i.OfferExpiresAt <= context.At).ToList();
        foreach (var item in expired)
        {
            Move(item, OrderItemStatus.Abandoned, "The offer expired before payment", context, providerReference: null);
        }

        return expired.Count;
    }

    /// <summary>The supplier confirmed the booking at the agreed price, directly or found by reconciliation.</summary>
    public Result<OrderItemStatus, OrderTransitionError> Confirm(
        Guid itemId, string providerId, string supplierLocator, TransitionContext context, TicketingStatus? ticketing = TicketingStatus.Pending,
        DateTimeOffset? ticketingDeadline = null)
    {
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(supplierLocator))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(supplierLocator)));
        }

        if (Find(itemId) is { Status: OrderItemStatus.Confirmed } confirmed
            && (confirmed.ProviderId != providerId || confirmed.SupplierLocator != supplierLocator))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ConflictingReference(nameof(supplierLocator)));
        }

        // ADR 0040: a booking found after the hold was released can never be charged, so it is never confirmed.
        if (Find(itemId) is { } late && IsUnchargedLateBooking(late))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.HoldReleased(itemId));
        }

        var result = Transition(itemId, OrderItemStatus.Confirmed, "Supplier booking confirmed", context, $"{providerId}:{supplierLocator}",
            OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation, OrderItemStatus.ManualReview);
        if (result.IsSuccess)
        {
            // A late booking confirmed with its hold intact is an ordinary booking from now on (the timeline keeps its history).
            Find(itemId)!.RecordSupplierBooking(providerId, supplierLocator, ticketing, ticketingDeadline);
            Find(itemId)!.ClearBookedAfterRelease();
        }

        return result;
    }

    /// <summary>
    /// ADR 0040: the supplier holds a booking for an item already concluded not booked (Failed), so its hold may be
    /// released already. The only way out of Failed: to ManualReview, with the booking as <c>provider:locator</c> on the
    /// timeline (ADR 0025's mismatch path) and its tickets recorded if any (so it never "lapses" while ticketed). It is
    /// never charged or ticketed until a person decides: cancelled at the supplier, or accepted while the hold is held.
    /// A repeat with the same booking is a no-op; another booking is a conflict.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> FoundBookedAfterFailure(
        Guid itemId, string providerId, string supplierLocator, TicketingStatus? ticketing, IReadOnlyList<string>? ticketNumbers, TransitionContext context,
        DateTimeOffset? ticketingDeadline = null)
    {
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(supplierLocator))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(supplierLocator)));
        }

        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        if (item.BookedAfterReleaseAt is not null)
        {
            return item.ProviderId == providerId && item.SupplierLocator == supplierLocator
                ? Result<OrderItemStatus, OrderTransitionError>.Success(item.Status) // already recorded: a no-op
                : Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ConflictingReference(nameof(supplierLocator)));
        }

        if (item.Status is not OrderItemStatus.Failed)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.ManualReview));
        }

        item.RecordSupplierBooking(providerId, supplierLocator, ticketing, ticketingDeadline);
        var numbers = (ticketNumbers ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        if (item.Product is OrderProduct.Flight && numbers.Count > 0
            && numbers.All(n => n.Length <= OrderItem.MaxTicketNumberLength && !n.Contains(',', StringComparison.Ordinal))
            && string.Join(',', numbers) is { Length: <= OrderItem.MaxTicketNumbersLength } joined)
        {
            item.RecordTickets(joined);
        }

        item.MarkBookedAfterRelease(context.At);
        var hold = PaymentSettlementRequestedAt is null ? "is still held" : "was released";
        Move(item, OrderItemStatus.ManualReview,
            $"Alert: booked at the supplier after it was concluded not booked; the payment hold {hold}; never charged until a person decides",
            context, $"{providerId}:{supplierLocator}");
        return Result<OrderItemStatus, OrderTransitionError>.Success(OrderItemStatus.ManualReview);
    }

    /// <summary>
    /// ADR 0040: a booking found after its item was concluded not booked, once the order's payment was settled (the hold
    /// released, or the rest charged): it can never be charged, so it counts as Failed for the order and the customer,
    /// whatever staff do with it at the supplier.
    /// </summary>
    public bool IsUnchargedLateBooking(OrderItem item) => item.BookedAfterReleaseAt is not null && PaymentSettlementRequestedAt is not null;

    /// <summary>
    /// ADR 0036: the tickets of a booked flight are about to be asked for. Saved BEFORE the issue call (with the row
    /// version), so only the request that saved it sends; after an unknown outcome the item stays here and is settled
    /// only by a lookup, never by asking again. Only a flight, only from Confirmed.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> StartTicketing(Guid itemId, TransitionContext context)
    {
        if (Find(itemId) is { Product: not OrderProduct.Flight } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.Ticketing));
        }

        var result = Transition(itemId, OrderItemStatus.Ticketing, "Tickets requested from the supplier", context, SupplierReference(itemId), OrderItemStatus.Confirmed);
        if (result.IsSuccess)
        {
            Find(itemId)!.StartTicketing(context.At);
        }

        return result;
    }

    /// <summary>
    /// ADR 0036: the supplier issued the tickets (from the issue call, a lookup, or a booking that came back ticketed).
    /// Needs at least one ticket number; a repeat with other numbers is a conflict, never an overwrite.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> Fulfil(Guid itemId, IReadOnlyList<string> ticketNumbers, TransitionContext context)
    {
        var numbers = ticketNumbers.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        if (numbers.Count == 0 || numbers.Any(n => n.Length > OrderItem.MaxTicketNumberLength || n.Contains(',', StringComparison.Ordinal)))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(ticketNumbers)));
        }

        var joined = string.Join(',', numbers);
        if (Find(itemId) is { Status: OrderItemStatus.Fulfilled } fulfilled && fulfilled.TicketNumbers != joined)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ConflictingReference(nameof(ticketNumbers)));
        }

        if (Find(itemId) is { Product: not OrderProduct.Flight } hotel)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(hotel.Status, OrderItemStatus.Fulfilled));
        }

        if (joined.Length > OrderItem.MaxTicketNumbersLength)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(ticketNumbers)));
        }

        var result = Transition(itemId, OrderItemStatus.Fulfilled, $"Tickets issued: {joined}", context, SupplierReference(itemId),
            OrderItemStatus.Confirmed, OrderItemStatus.Ticketing);
        if (result.IsSuccess)
        {
            Find(itemId)!.RecordTickets(joined);
        }

        return result;
    }

    /// <summary>
    /// ADR 0036: the supplier definitely did not issue the tickets (a definitive refusal, or a lookup still unticketed
    /// after the conclusive window). Nothing is charged for the item; its booking is then cancelled at the supplier.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> FailFulfilment(Guid itemId, string reason, TransitionContext context)
    {
        var result = Transition(itemId, OrderItemStatus.FulfilmentFailed, reason, context, SupplierReference(itemId), OrderItemStatus.Ticketing);
        if (result.IsSuccess)
        {
            Find(itemId)!.FailFulfilment(context.At);
        }

        return result;
    }

    /// <summary>
    /// Records a ticketing lookup, or a supplier-cancellation step, that did not settle the item, and when to look again
    /// (no timeline entry). Only while the item is in ticketing or its supplier cancellation is open.
    /// </summary>
    public void RecordTicketingLookup(Guid itemId, DateTimeOffset at, DateTimeOffset nextLookupAt)
    {
        if (Find(itemId) is { } item && (item.Status is OrderItemStatus.Ticketing or OrderItemStatus.CancellationPending || item.AwaitsSupplierCancel))
        {
            item.RecordTicketingLookup(nextLookupAt);
            UpdatedAt = at;
            Revision++;
        }
    }

    /// <summary>Records a ticketing or supplier-cancellation step on the timeline (an alert, a note): not a status change.</summary>
    public void NoteFulfilment(Guid itemId, string reason, TransitionContext context)
    {
        if (Find(itemId) is { } item)
        {
            Record(item, item.Status, reason, context, SupplierReference(itemId));
        }
    }

    /// <summary>
    /// ADR 0036: the supplier cancellation of a failed item is about to be sent (saved first, so it is sent at most
    /// once per attempt and a crash is followed by a lookup). Only a FulfilmentFailed item not yet cancelled.
    /// </summary>
    public bool StartSupplierCancel(Guid itemId, DateTimeOffset lookUpAfter, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.FulfilmentFailed, SupplierCancelSettledAt: null } item)
        {
            return false;
        }

        item.StartSupplierCancel(context.At, lookUpAfter);
        Record(item, item.Status, "Supplier cancellation requested", context, SupplierReference(itemId));
        UpdatedAt = context.At;
        Revision++;
        return true;
    }

    /// <summary>
    /// ADR 0036: the supplier cancellation of a failed item has ended (cancelled, refused, or unresolved): recorded once.
    /// Only then is the item settled for the payment (the hold is released in the same save, by the caller).
    /// </summary>
    public bool SettleSupplierCancel(Guid itemId, SupplierCancelOutcome outcome, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.FulfilmentFailed, SupplierCancelSettledAt: null } item)
        {
            return false;
        }

        item.SettleSupplierCancel(outcome, context.At);
        Record(item, item.Status, reason, context, SupplierReference(itemId));
        return true;
    }

    /// <summary>ADR 0036: the supplier's ticketing deadline is near and the tickets are not issued: recorded once.</summary>
    public bool WarnTicketingDeadline(Guid itemId, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { TicketingDeadlineWarnedAt: null } item || !(item.AwaitsTickets || item.Status is OrderItemStatus.Ticketing))
        {
            return false;
        }

        item.WarnTicketingDeadline(context.At);
        Record(item, item.Status, reason, context, SupplierReference(itemId));
        return true;
    }

    /// <summary>ADR 0036: the ticketing outcome is still unknown after its limit: escalated to a person once.</summary>
    public bool EscalateTicketing(Guid itemId, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.Ticketing, TicketingEscalatedAt: null } item)
        {
            return false;
        }

        item.EscalateTicketing(context.At);
        Record(item, item.Status, reason, context, SupplierReference(itemId));
        return true;
    }

    /// <summary>
    /// The supplier definitely has no booking: a definitive refusal while booking, or reconciliation confirming absence
    /// after the supplier's consistency window, or an operator's decision in manual review. Only now may payment be voided.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> Fail(Guid itemId, string reason, TransitionContext context) =>
        Transition(itemId, OrderItemStatus.Failed, reason, context, providerReference: null,
            OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation, OrderItemStatus.ManualReview);

    /// <summary>The booking outcome is unknown (timeout, ambiguous error): reconcile by our reference, never resubmit.</summary>
    public Result<OrderItemStatus, OrderTransitionError> AwaitConfirmation(Guid itemId, string reason, TransitionContext context) =>
        Transition(itemId, OrderItemStatus.PendingConfirmation, reason, context, providerReference: null, OrderItemStatus.Booking);

    /// <summary>
    /// A person must decide: reconciliation is unresolved after its limit, or a booking exists but not as agreed
    /// (a supplier mismatch, found while booking or reconciling).
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> RequireManualReview(Guid itemId, string reason, TransitionContext context, string? providerReference = null) =>
        Transition(itemId, OrderItemStatus.ManualReview, reason, context, providerReference,
            OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation);

    /// <summary>
    /// The item went to review because the supplier holds a booking that is not as agreed (recorded with its
    /// <c>provider:locator</c>). Such an item is never failed by a later "not found": a booking was seen under our
    /// reference, so its absence now proves nothing (a person decides).
    /// </summary>
    public bool HadSupplierMismatch(Guid itemId) =>
        _timeline.Any(e => e.ItemId == itemId && e.ToStatus == nameof(OrderItemStatus.ManualReview) && e.ProviderReference is not null);

    /// <summary>The supplier booking last seen not as agreed for this item (its provider and locator), if any.</summary>
    public (string ProviderId, string Locator)? MismatchedBooking(Guid itemId) =>
        _timeline.LastOrDefault(e => e.ItemId == itemId && e.ToStatus == nameof(OrderItemStatus.ManualReview)
                && e.ProviderReference is { } candidate && candidate.Contains(':', StringComparison.Ordinal) && !Guid.TryParse(candidate, out _))
            ?.ProviderReference is { } reference && reference.IndexOf(':', StringComparison.Ordinal) is > 0 and var separator && separator < reference.Length - 1
            ? (reference[..separator], reference[(separator + 1)..])
            : null;

    /// <summary>
    /// A confirmed booking cancelled at the supplier after the charge (ADR 0027), with the supplier desk's reference as
    /// evidence: recorded as a fact, before any refund is decided. Only a confirmed item. A flight is cancelled through
    /// the supplier (ADR 0037, <see cref="RequestSupplierCancellation"/>); its desk record is accepted only once the
    /// supplier has refused that cancellation, when staff act at its desk.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> CancelConfirmed(Guid itemId, string deskReference, TransitionContext context) =>
        string.IsNullOrWhiteSpace(deskReference)
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(deskReference)))
            : Find(itemId) is { Product: OrderProduct.Flight } flight && !flight.SupplierRefusedCancellation
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(flight.Status, OrderItemStatus.Cancelled))
            : Transition(itemId, OrderItemStatus.Cancelled, "Cancelled at the supplier after the booking was confirmed", context, deskReference,
                OrderItemStatus.Confirmed, OrderItemStatus.Fulfilled);

    /// <summary>
    /// ADR 0037: staff cancel a booked flight at the supplier. Saved BEFORE the call, with when to look it up if the
    /// answer is lost, so only the request that saved it sends and the Worker never looks while it may be in flight.
    /// Only a flight booked with a supplier (Confirmed, awaiting its tickets or not, or Fulfilled).
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> RequestSupplierCancellation(Guid itemId, DateTimeOffset lookUpAfter, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        // ADR 0040: also a flight found booked after it was concluded not booked, from its review.
        if (item.Product is not OrderProduct.Flight || item.ProviderId is null || item.SupplierLocator is null
            || !(item.Status is OrderItemStatus.Confirmed or OrderItemStatus.Fulfilled
                || (item.Status is OrderItemStatus.ManualReview && item.BookedAfterReleaseAt is not null)))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.CancellationPending));
        }

        item.RequestSupplierCancellation(context.At, lookUpAfter);
        Move(item, OrderItemStatus.CancellationPending, reason, context, SupplierReference(itemId));
        return Result<OrderItemStatus, OrderTransitionError>.Success(OrderItemStatus.CancellationPending);
    }

    /// <summary>
    /// ADR 0037: the supplier cancelled the booking (its answer, or a lookup), with what it did and what it refunds when
    /// it says. A refund in another currency than the agreed price's is not taken as stated (never mixed without FX).
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> ConfirmSupplierCancellation(Guid itemId, string? kind, Money? supplierRefund, TransitionContext context)
    {
        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        if (item.Status is not OrderItemStatus.CancellationPending)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.Cancelled));
        }

        var stated = supplierRefund is { } refund && refund.Currency == item.AgreedPrice.Currency && refund.Amount >= 0 ? refund.Amount : (decimal?)null;
        item.ConfirmSupplierCancellation(kind, stated, context.At);
        var refundText = stated is { } amount
            ? $"supplier refund {amount} {item.AgreedPrice.Currency.Value}"
            : supplierRefund is { } other ? $"supplier refund stated in {other.Currency.Value}, not the agreed currency: not taken" : "supplier refund not stated";
        Move(item, OrderItemStatus.Cancelled, $"Cancelled at the supplier ({kind ?? "kind not stated"}); {refundText}", context, SupplierReference(itemId));
        return Result<OrderItemStatus, OrderTransitionError>.Success(OrderItemStatus.Cancelled);
    }

    /// <summary>
    /// ADR 0037: the supplier definitely refused the cancellation. A flight never ticketed (and so never charged) is
    /// cancelled anyway: it lapses at its ticketing deadline at no cost, and is never ticketed now (ADR 0036's rule),
    /// unless the supplier showed tickets for it after the request: then nothing lapses, so it stays CancellationPending,
    /// escalated to a person and still looked up at <paramref name="lookUpAgainAt"/>, and the hold is not released. Any
    /// other flight goes back to what it was: the booking stands, and staff may record a desk cancellation after this.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> RefuseSupplierCancellation(Guid itemId, string reason, DateTimeOffset lookUpAgainAt, TransitionContext context)
    {
        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        if (item.Status is not OrderItemStatus.CancellationPending)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, item.CancellingFrom));
        }

        if (item.NeverTicketed && item.LateTicketsSeenAt is not null)
        {
            item.RecordTicketingLookup(lookUpAgainAt);
            item.EscalateCancellation(context.At);
            Record(item, item.Status, $"Alert: {reason}, while the supplier shows tickets issued after the request; never charged, the hold stays and a person settles it with the supplier",
                context, SupplierReference(itemId));
            return Result<OrderItemStatus, OrderTransitionError>.Success(OrderItemStatus.CancellationPending);
        }

        item.RefuseSupplierCancellation(context.At);
        if (item.NeverTicketed)
        {
            Move(item, OrderItemStatus.Cancelled, $"{reason}; never ticketed, the booking lapses at its ticketing deadline at no cost", context, SupplierReference(itemId));
            return Result<OrderItemStatus, OrderTransitionError>.Success(OrderItemStatus.Cancelled);
        }

        var back = item.CancellingFrom;
        Move(item, back, $"{reason}; the booking stands", context, SupplierReference(itemId));
        return Result<OrderItemStatus, OrderTransitionError>.Success(back);
    }

    /// <summary>
    /// ADR 0037: a lookup shows the booking still active after the cancellation's answer was lost, so the cancellation is
    /// sent again (the port's cancel is idempotent by our reference). Saved before the call, like the first.
    /// </summary>
    public bool RetrySupplierCancellation(Guid itemId, DateTimeOffset lookUpAfter, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.CancellationPending } item)
        {
            return false;
        }

        item.StartSupplierCancel(context.At, lookUpAfter);
        Record(item, item.Status, reason, context, SupplierReference(itemId));
        return true;
    }

    /// <summary>
    /// ADR 0037: a lookup shows tickets issued for a never-ticketed flight after its cancellation was requested. Recorded
    /// once (true the first time), so the alert is raised once and a refusal can no longer let the booking "lapse".
    /// </summary>
    public bool NoteLateTickets(Guid itemId, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.CancellationPending, LateTicketsSeenAt: null } item || !item.NeverTicketed)
        {
            return false;
        }

        item.SeeLateTickets(context.At);
        Record(item, item.Status, "Alert: the supplier shows tickets issued after the cancellation was requested; they were never charged, the cancellation voids them", context,
            SupplierReference(itemId));
        return true;
    }

    /// <summary>ADR 0037: a staff cancellation still unresolved after its limit: escalated to a person once (it keeps being looked up).</summary>
    public bool EscalateSupplierCancellation(Guid itemId, string reason, TransitionContext context)
    {
        if (Find(itemId) is not { Status: OrderItemStatus.CancellationPending, CancellationEscalatedAt: null } item)
        {
            return false;
        }

        item.EscalateCancellation(context.At);
        Record(item, item.Status, reason, context, SupplierReference(itemId));
        return true;
    }

    /// <summary>
    /// Records a refund step on the timeline (ADR 0027: opened, decided, refunded or failed), on the cancelled items or, for
    /// a goodwill refund, the first item. Not a status change.
    /// </summary>
    public void NoteRefund(IReadOnlyCollection<Guid> itemIds, string reason, TransitionContext context, string? providerReference)
    {
        var items = itemIds.Count > 0 ? _items.Where(i => itemIds.Contains(i.Id)).ToList() : _items.Take(1).ToList();
        foreach (var item in items)
        {
            Record(item, item.Status, reason, context, providerReference);
        }
    }

    /// <summary>Whether any item of this order was ever in manual review (ADR 0027: its refunds always need a second person).</summary>
    public bool WasEverInReview => _timeline.Any(e => e.ToStatus == nameof(OrderItemStatus.ManualReview));

    /// <summary>
    /// A staff outcome for an item in review (ADR 0025): the supplier booking was cancelled at the supplier's desk, with
    /// its reference as evidence. Nothing is booked any more, so nothing is charged for it (the hold follows the order's
    /// settlement).
    /// </summary>
    /// <remarks>
    /// Only for a booking that was seen under our reference (a mismatch): an item in review because its outcome is
    /// unknown leaves review only through a supplier lookup, never through a person's statement that releases the hold.
    /// </remarks>
    public Result<OrderItemStatus, OrderTransitionError> CancelledAtSupplier(Guid itemId, string deskReference, TransitionContext context) =>
        string.IsNullOrWhiteSpace(deskReference)
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference(nameof(deskReference)))
            : MismatchedBooking(itemId) is null
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference("supplierBooking"))
            // ADR 0040: a late flight booking is cancelled through the supplier first; its desk record only after a refusal.
            : Find(itemId) is { Product: OrderProduct.Flight, BookedAfterReleaseAt: not null } late && !late.SupplierRefusedCancellation
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(late.Status, OrderItemStatus.Failed))
            : Transition(itemId, OrderItemStatus.Failed, "Cancelled at the supplier by operations; nothing is booked", context, deskReference,
                OrderItemStatus.ManualReview);

    /// <summary>
    /// A staff outcome for an item in review (ADR 0025): the booking seen not as agreed is accepted, because a person
    /// checked that its travellers and flights are the customer's and its price is not above the agreed one. It is
    /// confirmed under that supplier reference, and the agreed price is charged, never more.
    /// </summary>
    public Result<OrderItemStatus, OrderTransitionError> AcceptAsBooked(Guid itemId, TransitionContext context) =>
        Find(itemId) is not { } item
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId))
            : item.Status is not OrderItemStatus.ManualReview
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, OrderItemStatus.Confirmed))
            : IsUnchargedLateBooking(item)
            ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.HoldReleased(itemId))
            : MismatchedBooking(itemId) is not { } booking
                ? Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.MissingReference("supplierBooking"))
                : ConfirmSeen(item, booking, context);

    // A late booking found ticketed (ADR 0040) keeps its tickets: confirmed and fulfilled in the same change.
    private Result<OrderItemStatus, OrderTransitionError> ConfirmSeen(OrderItem item, (string ProviderId, string Locator) booking, TransitionContext context)
    {
        var tickets = item.TicketNumbers;
        var result = Confirm(item.Id, booking.ProviderId, booking.Locator, context, tickets is null ? TicketingStatus.Pending : TicketingStatus.Issued);
        return result.IsSuccess && tickets is not null ? Fulfil(item.Id, tickets.Split(","), context) : result;
    }

    /// <summary>
    /// Once every item's booking is settled (none booking, pending, in review, or a flight still awaiting its tickets):
    /// the charge for the chargeable items (ticketed flights, ADR 0036, and confirmed hotels), or, with none, the release
    /// of the hold. Once per order (null again afterwards, or while anything is unsettled). The caller publishes it in the
    /// same save, so it is never lost (F-25). Recorded on the timeline with the payment as the provider reference.
    /// Capture only ever follows a confirmed booking and, for a flight, issued tickets (booking rules).
    /// </summary>
    public PaymentSettlement? SettlePayment(TransitionContext context)
    {
        if (PaymentAuthorizationId is null || PaymentSettlementRequestedAt is not null || !Guid.TryParse(PaymentAuthorizationId, out var paymentId)
            || _items.Any(i => i.Status is OrderItemStatus.Booking or OrderItemStatus.PendingConfirmation or OrderItemStatus.ManualReview or OrderItemStatus.Ticketing
                || i.AwaitsTickets || i.AwaitsSupplierCancel || i.Status is OrderItemStatus.CancellationPending))
        {
            return null;
        }

        PaymentSettlementRequestedAt = context.At;
        var confirmed = _items.Where(i => i.IsChargeable).ToList();
        if (confirmed.Count == 0)
        {
            var why = _items.Any(i => i.Status is OrderItemStatus.Cancelled && i.BookedAfterReleaseAt is null)
                ? "The booking was cancelled before it was charged: the payment hold is to be released"
                : "Nothing was booked: the payment hold is to be released";
            foreach (var item in _items)
            {
                Record(item, item.Status, why, context, PaymentAuthorizationId);
            }

            return new PaymentSettlement.Release(paymentId);
        }

        var amount = confirmed.Select(i => i.AgreedPrice).Aggregate((sum, price) => sum + price);
        foreach (var item in confirmed)
        {
            var done = item.Status is OrderItemStatus.Fulfilled ? "Tickets issued" : "Booking confirmed";
            Record(item, item.Status, $"{done}: {amount.Amount} {amount.Currency.Value} to be charged", context, PaymentAuthorizationId);
        }

        return new PaymentSettlement.Capture(paymentId, amount);
    }

    /// <summary>
    /// Records that reconciliation looked the item's booking up without settling it, and when to look again (backoff): not
    /// a status change, so no timeline entry.
    /// </summary>
    public void RecordBookingLookup(Guid itemId, DateTimeOffset at, DateTimeOffset nextLookupAt)
    {
        if (Find(itemId) is { } item)
        {
            item.RecordLookup(nextLookupAt);
            UpdatedAt = at;
            Revision++;
        }
    }

    /// <summary>Records a check of an item in manual review that did not settle it (no status change).</summary>
    public void NoteReviewCheck(Guid itemId, string reason, TransitionContext context)
    {
        if (Find(itemId) is { Status: OrderItemStatus.ManualReview } item)
        {
            Record(item, item.Status, reason, context, providerReference: null);
        }
    }

    public static bool IsValidCustomerId(string? customerId) =>
        !string.IsNullOrWhiteSpace(customerId) && customerId.Length <= MaxCustomerIdLength;

    // ADR 0036: what an item counts as for the order's status. A flight awaiting or in ticketing is still pending; a
    // ticketed one is confirmed; one whose tickets failed is failed. ADR 0040: a late booking that can no longer be
    // charged is failed, whatever happens to it at the supplier; with the hold still held it is in review until decided.
    private OrderItemStatus Effective(OrderItem item) => item switch
    {
        _ when IsUnchargedLateBooking(item) => OrderItemStatus.Failed,
        { BookedAfterReleaseAt: not null, Status: OrderItemStatus.ManualReview or OrderItemStatus.CancellationPending } => OrderItemStatus.ManualReview,
        { AwaitsTickets: true } or { AwaitsSupplierCancel: true } => OrderItemStatus.Ticketing,
        // ADR 0037: the booking stands until the supplier cancels it, so it counts as what it was (a flight awaiting its
        // tickets is still pending).
        { Status: OrderItemStatus.CancellationPending } => item.TicketNumbers is not null || !item.TicketsRequired ? OrderItemStatus.Confirmed : OrderItemStatus.Ticketing,
        { Status: OrderItemStatus.Fulfilled } => OrderItemStatus.Confirmed,
        { Status: OrderItemStatus.FulfilmentFailed } => OrderItemStatus.Failed,
        _ => item.Status,
    };

    private string? SupplierReference(Guid itemId) =>
        Find(itemId) is { ProviderId: { } provider, SupplierLocator: { } locator } ? $"{provider}:{locator}" : null;

    internal static OrderStatus Derive(IReadOnlyList<OrderItemStatus> items)
    {
        if (items.Any(s => s is OrderItemStatus.Booking or OrderItemStatus.PendingConfirmation or OrderItemStatus.ManualReview or OrderItemStatus.Ticketing))
        {
            return OrderStatus.Pending;
        }

        if (items.All(s => s is OrderItemStatus.Confirmed))
        {
            return OrderStatus.Confirmed;
        }

        if (items.All(s => s is OrderItemStatus.Failed))
        {
            return OrderStatus.Failed;
        }

        if (items.Any(s => s is OrderItemStatus.Cancelled) && items.All(s => s is OrderItemStatus.Cancelled or OrderItemStatus.Failed))
        {
            return OrderStatus.Cancelled;
        }

        if (items.Any(s => s is OrderItemStatus.Confirmed)
            && items.All(s => s is OrderItemStatus.Confirmed or OrderItemStatus.Failed or OrderItemStatus.Cancelled))
        {
            return OrderStatus.PartiallyConfirmed;
        }

        if (items.All(s => s is OrderItemStatus.Abandoned))
        {
            return OrderStatus.Abandoned;
        }

        return items.Any(s => s is OrderItemStatus.AwaitingPayment) ? OrderStatus.AwaitingPayment : OrderStatus.Draft;
    }

    private Result<OrderItemStatus, OrderTransitionError> Transition(
        Guid itemId, OrderItemStatus to, string reason, TransitionContext context, string? providerReference, params OrderItemStatus[] allowedFrom)
    {
        if (Find(itemId) is not { } item)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.ItemNotFound(itemId));
        }

        if (item.Status == to)
        {
            return Result<OrderItemStatus, OrderTransitionError>.Success(to); // already applied: a no-op
        }

        if (!allowedFrom.Contains(item.Status))
        {
            return Result<OrderItemStatus, OrderTransitionError>.Failure(new OrderTransitionError.Illegal(item.Status, to));
        }

        Move(item, to, reason, context, providerReference);
        return Result<OrderItemStatus, OrderTransitionError>.Success(to);
    }

    private void Move(OrderItem item, OrderItemStatus to, string reason, TransitionContext context, string? providerReference)
    {
        var from = item.Status;
        item.MoveTo(to);
        Record(item, from, reason, context, providerReference);
    }

    private void Record(OrderItem item, OrderItemStatus? from, string reason, TransitionContext context, string? providerReference)
    {
        _timeline.Add(new OrderTimelineEntry(Id, item.Id, context.At, context.Actor, from?.ToString(), item.Status.ToString(), reason, context.CorrelationId, providerReference));
        UpdatedAt = context.At;
        Revision++;
    }

    private OrderItem? Find(Guid itemId) => _items.SingleOrDefault(i => i.Id == itemId);
}

/// <summary>
/// One flight booking in an order. Its <see cref="Id"/> is our client reference at the supplier and the basis of the
/// capture idempotency key (ADR 0005). Status changes only through <see cref="Order"/>.
/// </summary>
/// <summary>How the supplier cancellation of a flight whose tickets failed ended (ADR 0036).</summary>
internal enum SupplierCancelOutcome
{
    /// <summary>The supplier cancelled the booking (or voided its tickets), or a lookup shows it cancelled or gone.</summary>
    Cancelled,

    /// <summary>The supplier refused; being unticketed, the booking lapses at its ticketing deadline at no cost.</summary>
    Refused,

    /// <summary>Not settled within the limit (or tickets the supplier will not void): a person acts, with an alert.</summary>
    Unresolved,
}

internal sealed class OrderItem
{
    private OrderItem()
    {
    }

    internal OrderItem(Guid id, Guid selectedOfferId, ItemPrice price, DateTimeOffset offerExpiresAt, PriceConsent? consent, OrderProduct product = OrderProduct.Flight)
    {
        Id = id;
        Product = product;
        SelectedOfferId = selectedOfferId;
        SetPrice(price);
        OfferExpiresAt = offerExpiresAt;
        AcceptedPriceQuoteId = consent?.AcceptedPriceQuoteId;
        PriceAcceptedAt = consent?.AcceptedAt;
        Status = OrderItemStatus.Draft;
        TicketsRequired = product is OrderProduct.Flight; // ADR 0036; rows from before it keep the column's default, false
    }

    public Guid Id { get; private set; }

    /// <summary>What the item books: a flight (the default, for items created before hotels) or a hotel stay.</summary>
    public OrderProduct Product { get; private set; }

    /// <summary>The Flights or Hotels selection this item books (at most one order item per selection).</summary>
    public Guid SelectedOfferId { get; private set; }

    /// <summary>
    /// The customer's total they agreed to (ADR 0038: <see cref="SupplierPrice"/> + <see cref="Markup"/> + <see cref="ServiceFee"/>, less <see cref="Discount"/>):
    /// the amount to authorize and, once booked, capture. Never sent to the supplier.
    /// </summary>
    public Money AgreedPrice { get; private set; }

    /// <summary>The supplier's net price the customer agreed to (ADR 0038): what the supplier is sent and checked against. Internal data.</summary>
    public Money SupplierPrice => new(SupplierPriceAmount, AgreedPrice.Currency);

    /// <summary>Our markup on <see cref="SupplierPrice"/>. Internal data: never shown to customers on its own.</summary>
    public Money Markup => new(MarkupAmount, AgreedPrice.Currency);

    /// <summary>Our service fee: shown to customers as its own line.</summary>
    public Money ServiceFee => new(ServiceFeeAmount, AgreedPrice.Currency);

    /// <summary>The pricing rule that set the markup and fee, with its version; null when none applied.</summary>
    public Guid? PricingRuleId { get; private set; }

    public int? PricingRuleVersion { get; private set; }

    /// <summary>The agreed price's make-up (ADR 0038).</summary>
    public ItemPrice Price => ItemPrice.Of(SupplierPrice, Markup, ServiceFee, PricingRuleId, PricingRuleVersion).WithDiscount(Discount);

    /// <summary>The promo code's discount in the agreed price (ADR 0054); zero without one.</summary>
    public Money Discount => new(DiscountAmount, AgreedPrice.Currency);

    /// <summary>The promo code applied, and Pricing's record of its use; null without one.</summary>
    public string? PromoCode { get; private set; }

    public Guid? PromoRedemptionId { get; private set; }

    // Stored next to the agreed price, in its currency; a database check keeps Agreed = Supplier + Markup + Fee - Discount. Items from
    // before ADR 0038 were backfilled with the supplier's price as the agreed one and no charges.
    private decimal SupplierPriceAmount { get; set; }

    private decimal MarkupAmount { get; set; }

    private decimal ServiceFeeAmount { get; set; }

    private decimal DiscountAmount { get; set; }

    /// <summary>
    /// What the customer gets back for this item when the supplier refunds us <paramref name="supplierRefund"/> (ADR 0038):
    /// see <see cref="ItemPrice.CustomerRefund"/>.
    /// </summary>
    public decimal CustomerRefundFor(decimal supplierRefund, Money cancellationFee, bool refundServiceFee) =>
        Price.CustomerRefund(supplierRefund, cancellationFee, refundServiceFee);

    /// <summary>
    /// What a hotel rate's cancellation terms apply to (ADR 0038): what was paid, less our service fee when it is not
    /// refunded.
    /// </summary>
    public decimal TermsRefundBase(bool refundServiceFee) => Math.Max(0, AgreedPrice.Amount - (refundServiceFee ? 0 : ServiceFeeAmount));

    private void SetPrice(ItemPrice price)
    {
        AgreedPrice = price.Total;
        SupplierPriceAmount = price.Supplier.Amount;
        MarkupAmount = price.Markup.Amount;
        ServiceFeeAmount = price.ServiceFee.Amount;
        PricingRuleId = price.RuleId;
        PricingRuleVersion = price.RuleVersion;
        DiscountAmount = price.Discount.Amount;
        if (DiscountAmount == 0)
        {
            (PromoCode, PromoRedemptionId) = (null, null);
        }
    }

    internal void SetDiscount(string promoCode, Guid redemptionId, Money discount)
    {
        SetPrice(Price.WithDiscount(discount));
        (PromoCode, PromoRedemptionId) = (promoCode, redemptionId);
    }

    internal void ClearDiscount() => SetPrice(Price.WithDiscount(new Money(0m, AgreedPrice.Currency)));

    public DateTimeOffset OfferExpiresAt { get; private set; }

    /// <summary>Consent evidence (F-01): the accepted price quote, when the agreed price was an accepted change.</summary>
    public Guid? AcceptedPriceQuoteId { get; private set; }

    public DateTimeOffset? PriceAcceptedAt { get; private set; }

    public OrderItemStatus Status { get; private set; }

    public string? ProviderId { get; private set; }

    /// <summary>The supplier's booking locator (PNR or order id), once confirmed.</summary>
    public string? SupplierLocator { get; private set; }

    /// <summary>Whether the supplier has issued the tickets, once a flight is confirmed; null for a hotel.</summary>
    public TicketingStatus? Ticketing { get; private set; }

    /// <summary>
    /// When the order moved to Booking: the supplier may have received the booking from then on, so it dates the
    /// supplier's consistency window and the limit before a person must look (booking reconciliation).
    /// </summary>
    public DateTimeOffset? BookingStartedAt { get; private set; }

    /// <summary>What travellers the item needs (Q9); null for items created before it was recorded.</summary>
    public TravellerNeeds? TravellerNeeds { get; private set; }

    internal void SetTravellerNeeds(TravellerNeeds needs) => TravellerNeeds = needs;

    /// <summary>A hotel rate's agreed cancellation terms (ADR 0030 §7); null for a flight.</summary>
    public CancellationTerms? CancellationTerms { get; private set; }

    internal void SetCancellationTerms(CancellationTerms terms) => CancellationTerms = terms;

    internal void MoveTo(OrderItemStatus status) => Status = status;

    internal void RefreshTerms(DateTimeOffset offerExpiresAt, ItemPrice? price, PriceConsent? consent)
    {
        OfferExpiresAt = offerExpiresAt;
        if (price is not null && consent is not null)
        {
            SetPrice(price);
            AcceptedPriceQuoteId = consent.AcceptedPriceQuoteId;
            PriceAcceptedAt = consent.AcceptedAt;
        }
    }

    internal void RecordConsent(PriceConsent consent)
    {
        AcceptedPriceQuoteId = consent.AcceptedPriceQuoteId;
        PriceAcceptedAt = consent.AcceptedAt;
    }

    internal void RecordSupplierBooking(string providerId, string supplierLocator, TicketingStatus? ticketing, DateTimeOffset? ticketingDeadline)
    {
        ProviderId = providerId;
        SupplierLocator = supplierLocator;
        Ticketing = ticketing;
        TicketingDeadline = ticketingDeadline ?? TicketingDeadline;
    }

    public const int MaxTicketNumberLength = 20;
    public const int MaxTicketNumbersLength = 300;

    /// <summary>When the supplier lets the unticketed booking lapse (ADR 0036), when it says.</summary>
    public DateTimeOffset? TicketingDeadline { get; private set; }

    /// <summary>When the tickets were asked for: dates the ticketing lookup window (ADR 0036).</summary>
    public DateTimeOffset? TicketingStartedAt { get; private set; }

    /// <summary>The issued ticket numbers, comma-separated, once fulfilled.</summary>
    public string? TicketNumbers { get; private set; }

    public int TicketingLookups { get; private set; }

    public DateTimeOffset? NextTicketingLookupAt { get; private set; }

    /// <summary>
    /// Whether the item needs issued tickets before it is charged (ADR 0036): a flight ordered since then. Items from
    /// before keep the column's default (false), so orders already settled keep their meaning.
    /// </summary>
    public bool TicketsRequired { get; private set; }

    /// <summary>When the tickets were definitely not issued: dates the supplier cancellation's limit.</summary>
    public DateTimeOffset? FulfilmentFailedAt { get; private set; }

    public DateTimeOffset? TicketingDeadlineWarnedAt { get; private set; }

    public DateTimeOffset? TicketingEscalatedAt { get; private set; }

    /// <summary>When the supplier cancellation of a failed item was last sent.</summary>
    public DateTimeOffset? SupplierCancelStartedAt { get; private set; }

    /// <summary>When, and how, the supplier cancellation of a failed item ended.</summary>
    public DateTimeOffset? SupplierCancelSettledAt { get; private set; }

    public SupplierCancelOutcome? SupplierCancelOutcome { get; private set; }

    public const int MaxCancellationKindLength = 20;

    /// <summary>When staff sent the flight's cancellation to the supplier (ADR 0037): dates its unresolved limit.</summary>
    public DateTimeOffset? CancellationRequestedAt { get; private set; }

    /// <summary>What the supplier's cancellation did (BookingCancelled, TicketsVoided, TicketsRefunded), when it says.</summary>
    public string? SupplierCancellationKind { get; private set; }

    /// <summary>What the supplier refunds for the cancelled flight, in the agreed price's currency; null when not stated.</summary>
    public decimal? SupplierRefundAmount { get; private set; }

    public DateTimeOffset? CancellationEscalatedAt { get; private set; }

    /// <summary>
    /// ADR 0040: when the supplier was found to hold a booking for this item after it was concluded not booked (Failed).
    /// Cleared once the booking is confirmed with its hold intact; the timeline keeps the history.
    /// </summary>
    public DateTimeOffset? BookedAfterReleaseAt { get; private set; }

    internal void MarkBookedAfterRelease(DateTimeOffset at) => BookedAfterReleaseAt = at;

    internal void ClearBookedAfterRelease() => BookedAfterReleaseAt = null;

    /// <summary>When a lookup first showed tickets for this never-ticketed flight after its cancellation was requested (ADR 0037).</summary>
    public DateTimeOffset? LateTicketsSeenAt { get; private set; }

    /// <summary>
    /// A flight that needs tickets and never had any: never charged (ADR 0036). A booking found after its item was
    /// concluded not booked (ADR 0040) that the supplier reported ticketed is treated as ticketed even without numbers, as
    /// a lookup showing tickets is elsewhere: the airline may hold a ticket, so it never lapses.
    /// </summary>
    public bool NeverTicketed =>
        TicketsRequired && Product is OrderProduct.Flight && TicketNumbers is null
        && !(BookedAfterReleaseAt is not null && Ticketing is TicketingStatus.Issued);

    /// <summary>What a cancellation-pending flight was, and goes back to if the supplier refuses: Fulfilled once ticketed.</summary>
    public OrderItemStatus CancellingFrom =>
        BookedAfterReleaseAt is not null ? OrderItemStatus.ManualReview // ADR 0040: a late booking goes back to review
        : TicketNumbers is not null ? OrderItemStatus.Fulfilled : OrderItemStatus.Confirmed;

    /// <summary>The supplier refused the staff cancellation of this flight (ADR 0037): staff may now record a desk cancellation.</summary>
    public bool SupplierRefusedCancellation =>
        CancellationRequestedAt is not null && SupplierCancelOutcome is Domain.SupplierCancelOutcome.Refused
        && (Status is OrderItemStatus.Confirmed or OrderItemStatus.Fulfilled || (Status is OrderItemStatus.ManualReview && BookedAfterReleaseAt is not null));

    /// <summary>
    /// A booked flight still waiting for its tickets (ADR 0036): not chargeable yet, until it has ticket numbers. A
    /// "ticketed" status without numbers is not proof. Items from before ADR 0036 never wait.
    /// </summary>
    public bool AwaitsTickets => TicketsRequired && Product is OrderProduct.Flight && Status is OrderItemStatus.Confirmed && TicketNumbers is null;

    /// <summary>A flight whose tickets failed and whose booking is still being cancelled at the supplier: the payment waits.</summary>
    public bool AwaitsSupplierCancel => Status is OrderItemStatus.FulfilmentFailed && SupplierCancelSettledAt is null;

    /// <summary>
    /// The flight's ticket numbers the customer may travel on (CUS-16): only while it is ticketed and stands (Fulfilled, or
    /// ticketed with its cancellation still pending). Empty for a cancelled or failed flight, and for a hotel.
    /// </summary>
    public IReadOnlyList<string> IssuedTicketNumbers =>
        TicketNumbers is { Length: > 0 } numbers && Status is OrderItemStatus.Fulfilled or OrderItemStatus.CancellationPending ? numbers.Split(',') : [];

    /// <summary>What is charged at settlement: ticketed flights and confirmed hotels (ADR 0036).</summary>
    public bool IsChargeable => Status is OrderItemStatus.Fulfilled || (Status is OrderItemStatus.Confirmed && !AwaitsTickets);

    internal void StartTicketing(DateTimeOffset at) => TicketingStartedAt = at;

    internal void RecordTickets(string ticketNumbers)
    {
        TicketNumbers = ticketNumbers;
        Ticketing = TicketingStatus.Issued;
    }

    internal void RecordTicketingLookup(DateTimeOffset nextLookupAt)
    {
        TicketingLookups++;
        NextTicketingLookupAt = nextLookupAt;
    }

    internal void FailFulfilment(DateTimeOffset at)
    {
        FulfilmentFailedAt = at;
        NextTicketingLookupAt = null; // the supplier cancellation is due at once
    }

    internal void StartSupplierCancel(DateTimeOffset at, DateTimeOffset lookUpAfter)
    {
        SupplierCancelStartedAt = at;
        NextTicketingLookupAt = lookUpAfter; // never looked at while it may still be in flight
    }

    internal void SettleSupplierCancel(SupplierCancelOutcome outcome, DateTimeOffset at)
    {
        SupplierCancelOutcome = outcome;
        SupplierCancelSettledAt = at;
    }

    internal void WarnTicketingDeadline(DateTimeOffset at) => TicketingDeadlineWarnedAt = at;

    // ADR 0037: a fresh attempt, sent now, looked up only after lookUpAfter; earlier lookups and outcomes are history.
    internal void RequestSupplierCancellation(DateTimeOffset at, DateTimeOffset lookUpAfter)
    {
        CancellationRequestedAt = at;
        SupplierCancelStartedAt = at;
        NextTicketingLookupAt = lookUpAfter;
        TicketingLookups = 0;
        SupplierCancelOutcome = null;
        SupplierCancelSettledAt = null;
        CancellationEscalatedAt = null;
        LateTicketsSeenAt = null;
        SupplierCancellationKind = null;
        SupplierRefundAmount = null;
    }

    internal void ConfirmSupplierCancellation(string? kind, decimal? supplierRefund, DateTimeOffset at)
    {
        SupplierCancellationKind = kind is { Length: > 0 and <= MaxCancellationKindLength } ? kind : null;
        SupplierRefundAmount = supplierRefund;
        SupplierCancelOutcome = Domain.SupplierCancelOutcome.Cancelled;
        SupplierCancelSettledAt = at;
        NextTicketingLookupAt = null;
    }

    internal void RefuseSupplierCancellation(DateTimeOffset at)
    {
        SupplierCancelOutcome = Domain.SupplierCancelOutcome.Refused;
        SupplierCancelSettledAt = at;
        NextTicketingLookupAt = null;
    }

    internal void EscalateCancellation(DateTimeOffset at) => CancellationEscalatedAt ??= at;

    internal void SeeLateTickets(DateTimeOffset at) => LateTicketsSeenAt = at;

    internal void EscalateTicketing(DateTimeOffset at) => TicketingEscalatedAt = at;

    internal void StartBooking(DateTimeOffset at) => BookingStartedAt = at;

    /// <summary>How many lookups did not settle the booking, and when reconciliation looks again.</summary>
    public int BookingLookups { get; private set; }

    public DateTimeOffset? NextBookingLookupAt { get; private set; }

    internal void RecordLookup(DateTimeOffset nextLookupAt)
    {
        BookingLookups++;
        NextBookingLookupAt = nextLookupAt;
    }
}

/// <summary>
/// An append-only record of one transition (booking-lifecycle.md, invariant 1): actor, time, from → to, reason,
/// correlation id and provider reference (a payment authorization or "provider:locator"). Never updated or deleted.
/// </summary>
internal sealed record OrderTimelineEntry(
    Guid OrderId,
    Guid? ItemId,
    DateTimeOffset At,
    string Actor,
    string? FromStatus,
    string ToStatus,
    string Reason,
    string? CorrelationId,
    string? ProviderReference)
{
    public long Id { get; private set; }
}
