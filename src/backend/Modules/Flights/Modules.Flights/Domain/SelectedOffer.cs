using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Domain;

/// <summary>
/// A snapshot of the ONE offer a customer selected from a search (Option 2, docs/progress.md). It is supplier-neutral:
/// port types plus the adapter's opaque offer token, which the core stores verbatim and never parses (ADR 0014).
/// It is not a booking: the price and availability are revalidated with the supplier before booking (booking rules).
/// </summary>
internal sealed class SelectedOffer
{
    private SelectedOffer()
    {
    }

    public const int MaxCustomerIdLength = 64;

    public Guid Id { get; private set; }

    /// <summary>
    /// The signed-in customer who made this selection (our internal customer id, from a validated token only), or null
    /// for an anonymous selection. Only its owner may revalidate it, accept its price or order it; an anonymous
    /// selection can be browsed and price-checked, but never ordered (Q8: sign-in before booking).
    /// </summary>
    public string? CustomerId { get; private set; }

    /// <summary>The search and the offer within it that the customer selected; unique together (idempotent selection).</summary>
    public Guid SearchId { get; private set; }

    public Guid OfferId { get; private set; }

    public string ProviderId { get; private set; } = string.Empty;

    /// <summary>The adapter-owned opaque offer token (<see cref="ProviderOfferRef.Value"/>).</summary>
    public string ProviderOfferToken { get; private set; } = string.Empty;

    public Money TotalPrice { get; private set; }

    /// <summary>When the supplier's offer expires (an instant, UTC).</summary>
    public DateTimeOffset OfferExpiresAt { get; private set; }

    public DateTimeOffset SelectedAt { get; private set; }

    public int Adults { get; private set; }

    public int Children { get; private set; }

    public int Infants { get; private set; }

    public CabinClass Cabin { get; private set; }

    public IReadOnlyList<FlightSlice> Slices { get; private set; } = [];

    /// <summary>
    /// The supplier's fare facts for this offer as last seen (at selection, then at each revalidation): for booking and
    /// receipts. Selections made before these were kept read as not stated.
    /// </summary>
    public FlightFare Fare
    {
        get => StoredFare ?? FlightFare.NotStated;
        private set => StoredFare = value;
    }

    public SelectedOfferStatus Status { get; private set; }

    /// <summary>
    /// The supplier requires travel documents for this offer (as of its last revalidation). Only then are they
    /// collected (Q9); until the supplier says so, they are not.
    /// </summary>
    public bool DocumentsRequired { get; private set; }

    /// <summary>The local date of the last arrival: the retention clock for travellers' personal data (Q9).</summary>
    public DateOnly LastTravelDate => DateOnly.FromDateTime(Slices[^1].Segments[^1].ArrivalLocal);

    /// <summary>When the supplier last revalidated the offer (an instant, UTC).</summary>
    public DateTimeOffset? RevalidatedAt { get; private set; }

    /// <summary>
    /// The price confirmed by the supplier AND agreed by the customer: the searched price when revalidation matched
    /// it, or a changed price the customer explicitly accepted. <see cref="TotalPrice"/> keeps what was selected.
    /// </summary>
    public Money? ConfirmedPrice
    {
        get => ToMoney(ConfirmedAmount, ConfirmedCurrency);
        private set => (ConfirmedAmount, ConfirmedCurrency) = FromMoney(value);
    }

    /// <summary>A changed price from the supplier, awaiting the customer's decision (F-01). Never charged unaccepted.</summary>
    public Money? QuotedPrice
    {
        get => ToMoney(QuotedAmount, QuotedCurrency);
        private set => (QuotedAmount, QuotedCurrency) = FromMoney(value);
    }

    /// <summary>Identifies <see cref="QuotedPrice"/>, so the customer accepts exactly the price they were shown.</summary>
    public Guid? PriceQuoteId { get; private set; }

    /// <summary>The last quote the customer accepted; accepting it again is an idempotent replay.</summary>
    public Guid? AcceptedPriceQuoteId { get; private set; }

    /// <summary>When the customer accepted that quote: consent evidence for the order (F-01).</summary>
    public DateTimeOffset? PriceAcceptedAt { get; private set; }

    /// <summary>The supplier's (net) price the customer has agreed to so far. Never shown to customers on its own (ADR 0038).</summary>
    public Money AgreedPrice => ConfirmedPrice ?? TotalPrice;

    /// <summary>
    /// Our markup and service fee on <see cref="AgreedPrice"/> (ADR 0038): priced at selection, then adopted with an
    /// accepted quote. Selections stored before charges were kept read as none.
    /// </summary>
    public OfferCharges Charges
    {
        get => StoredCharges ?? OfferCharges.None(AgreedPrice.Currency);
        private set => StoredCharges = value;
    }

    /// <summary>The charges on <see cref="QuotedPrice"/>, awaiting the customer's decision with it; null without a quote.</summary>
    public OfferCharges? QuotedCharges => QuotedPrice is { } quoted ? StoredQuotedCharges ?? OfferCharges.None(quoted.Currency) : null;

    /// <summary>What the customer agreed to pay: <see cref="AgreedPrice"/> plus <see cref="Charges"/>. The only total customers see.</summary>
    public Money CustomerAgreedTotal => Charges.AddedTo(AgreedPrice);

    /// <summary>What the customer is asked to accept: <see cref="QuotedPrice"/> plus <see cref="QuotedCharges"/>.</summary>
    public Money? CustomerQuotedTotal => QuotedPrice is { } quoted ? QuotedCharges!.AddedTo(quoted) : null;

    /// <summary>The customer total when the offer was selected, kept for comparison (<see cref="TotalPrice"/> plus its charges).</summary>
    public Money CustomerSelectedTotal => new(SelectedCustomerTotalAmount, TotalPrice.Currency);

    /// <summary>
    /// Not expired or sold out, so it can still be revalidated. This is NOT "ready to book": booking needs
    /// <see cref="SelectedOfferStatus.Confirmed"/> from a fresh revalidation, never Selected or PriceChanged.
    /// </summary>
    public bool IsAvailable => Status is not (SelectedOfferStatus.Expired or SelectedOfferStatus.SoldOut);

    // Persisted as plain columns: a nullable Money has no single-column form.
    private decimal? ConfirmedAmount { get; set; }

    private CurrencyCode? ConfirmedCurrency { get; set; }

    private decimal? QuotedAmount { get; set; }

    private CurrencyCode? QuotedCurrency { get; set; }

    // Null for rows stored before fare facts were kept.
    private FlightFare? StoredFare { get; set; }

    // Null for rows stored before charges were kept (ADR 0038): they read as none.
    private OfferCharges? StoredCharges { get; set; }

    private OfferCharges? StoredQuotedCharges { get; set; }

    // In TotalPrice's currency; the migration gives earlier rows their TotalAmount (no charges).
    private decimal SelectedCustomerTotalAmount { get; set; }

    /// <summary>
    /// Applies the supplier's current offer and our current charges on it (ADR 0038). The same supplier price AND the same
    /// markup and service fee as agreed confirm it; any other price (higher or lower, or another currency), or other
    /// charges at the same price (a pricing rule changed, F-05), become a quote the customer must accept (F-01): nothing
    /// is overwritten silently.
    /// </summary>
    /// <param name="charges">Our charges on <paramref name="current"/>'s price, priced now (never zero instead of a failure).</param>
    public void Revalidate(FlightOffer current, OfferCharges charges, DateTimeOffset now)
    {
        EnsureBookable();
        if (current.Reference.ProviderId != ProviderId)
        {
            throw new InvalidOperationException("A revalidated offer must come from the provider that offered it.");
        }

        EnsureChargesFor(current.TotalPrice, charges);

        // Some suppliers issue a new priced offer at revalidation, and that is the one later operations must use.
        ProviderOfferToken = current.Reference.Value;
        OfferExpiresAt = current.ExpiresAt;
        RevalidatedAt = now;

        // The latest fare facts; after a price change they describe the quoted price the customer is asked to accept.
        Fare = current.ConsistentFare;
        DocumentsRequired = current.DocumentsRequired;

        if (current.TotalPrice == AgreedPrice && charges.SameAmountsAs(Charges))
        {
            // The agreed charges stay as agreed (with the rule that set them); the per-passenger markups follow the fare
            // just adopted, whose breakdown may list the passenger types in another order.
            Charges = new OfferCharges(Charges.Markup, Charges.ServiceFee, charges.PerPersonMarkups, Charges.RuleId, Charges.RuleVersion);
            Status = SelectedOfferStatus.Confirmed;
            ConfirmedPrice = AgreedPrice;
            ClearQuote();
            return;
        }

        // The same changed quote (price and charges) keeps its id, so a customer accepting it in another tab is not sent
        // round a loop.
        if (Status is not SelectedOfferStatus.PriceChanged || QuotedPrice != current.TotalPrice || !QuotedCharges!.SameAmountsAs(charges))
        {
            PriceQuoteId = Guid.NewGuid();
        }

        Status = SelectedOfferStatus.PriceChanged;
        QuotedPrice = current.TotalPrice;
        StoredQuotedCharges = charges;
    }

    /// <summary>
    /// The customer accepts the quoted price by its id. Replaying the accepted quote succeeds again; any other quote
    /// is stale (the price changed again, or was never quoted), and an expired offer can no longer be accepted.
    /// </summary>
    public Result<SelectedOffer, AcceptPriceFailure> AcceptPrice(Guid priceQuoteId, DateTimeOffset now)
    {
        if (Status is SelectedOfferStatus.Expired)
        {
            return Result<SelectedOffer, AcceptPriceFailure>.Failure(AcceptPriceFailure.OfferExpired);
        }

        if (Status is SelectedOfferStatus.SoldOut)
        {
            return Result<SelectedOffer, AcceptPriceFailure>.Failure(AcceptPriceFailure.SoldOut);
        }

        if (Status is SelectedOfferStatus.Confirmed && AcceptedPriceQuoteId == priceQuoteId)
        {
            return Result<SelectedOffer, AcceptPriceFailure>.Success(this);
        }

        if (Status is not SelectedOfferStatus.PriceChanged || PriceQuoteId != priceQuoteId)
        {
            return Result<SelectedOffer, AcceptPriceFailure>.Failure(AcceptPriceFailure.StaleQuote);
        }

        if (OfferExpiresAt <= now)
        {
            MarkUnavailable(SelectedOfferStatus.Expired);
            return Result<SelectedOffer, AcceptPriceFailure>.Failure(AcceptPriceFailure.OfferExpired);
        }

        // The quote's price and its charges are agreed together.
        Status = SelectedOfferStatus.Confirmed;
        Charges = QuotedCharges!;
        ConfirmedPrice = QuotedPrice;
        AcceptedPriceQuoteId = priceQuoteId;
        PriceAcceptedAt = now;
        ClearQuote();
        return Result<SelectedOffer, AcceptPriceFailure>.Success(this);
    }

    /// <summary>F-02 or F-03: the offer can no longer be booked. Terminal; the customer searches again.</summary>
    public void MarkUnavailable(SelectedOfferStatus reason)
    {
        if (reason is not (SelectedOfferStatus.Expired or SelectedOfferStatus.SoldOut))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Only Expired or SoldOut make an offer unavailable.");
        }

        if (!IsAvailable)
        {
            return;
        }

        Status = reason;
        ClearQuote();
    }

    private void ClearQuote()
    {
        QuotedPrice = null;
        StoredQuotedCharges = null;
        PriceQuoteId = null;
    }

    private static void EnsureChargesFor(Money supplierPrice, OfferCharges charges)
    {
        ArgumentNullException.ThrowIfNull(charges);
        if (charges.Currency != supplierPrice.Currency)
        {
            throw new ArgumentException("Charges are in the currency of the price they are on (no FX).", nameof(charges));
        }
    }

    private void EnsureBookable()
    {
        if (!IsAvailable)
        {
            throw new InvalidOperationException($"A {Status} offer cannot be revalidated.");
        }
    }

    private static Money? ToMoney(decimal? amount, CurrencyCode? currency) =>
        amount is { } a && currency is { } c ? new Money(a, c) : null;

    private static (decimal?, CurrencyCode?) FromMoney(Money? money) => (money?.Amount, money?.Currency);

    /// <summary>Whether this caller may see and change the selection: its owner, or anyone for an anonymous selection.</summary>
    public bool IsVisibleTo(string? customerId) => CustomerId is null || string.Equals(CustomerId, customerId, StringComparison.Ordinal);

    /// <summary>Whether this signed-in customer owns the selection, so that it may be ordered.</summary>
    public bool IsOwnedBy(string? customerId) => CustomerId is not null && string.Equals(CustomerId, customerId, StringComparison.Ordinal);

    /// <summary>Takes the snapshot, with our charges on the offer's price. The offer must still be valid at <paramref name="now"/>.</summary>
    /// <param name="charges">Our markup and service fee on the offer, priced now with the current rules (ADR 0038).</param>
    /// <param name="customerId">The signed-in customer (internal id), or null when the selection is anonymous.</param>
    public static SelectedOffer Select(
        Guid searchId, Guid offerId, FlightSearchCriteria criteria, FlightOffer offer, OfferCharges charges, DateTimeOffset now, string? customerId = null)
    {
        if (offer.ExpiresAt <= now)
        {
            throw new InvalidOperationException("An expired offer cannot be selected.");
        }

        EnsureChargesFor(offer.TotalPrice, charges);

        if (customerId is not null && (customerId.Length is 0 or > MaxCustomerIdLength || string.IsNullOrWhiteSpace(customerId)))
        {
            throw new ArgumentException("A customer id is 1 to 64 characters.", nameof(customerId));
        }

        return new SelectedOffer
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            SearchId = searchId,
            OfferId = offerId,
            ProviderId = offer.Reference.ProviderId,
            ProviderOfferToken = offer.Reference.Value,
            TotalPrice = offer.TotalPrice,
            Charges = charges,
            SelectedCustomerTotalAmount = charges.AddedTo(offer.TotalPrice).Amount,
            OfferExpiresAt = offer.ExpiresAt,
            SelectedAt = now,
            Adults = criteria.Passengers.Adults,
            Children = criteria.Passengers.Children,
            Infants = criteria.Passengers.Infants,
            Cabin = criteria.Cabin,
            Slices = offer.Slices,
            Fare = offer.ConsistentFare,
            DocumentsRequired = offer.DocumentsRequired,
            Status = SelectedOfferStatus.Selected,
        };
    }
}

/// <summary>
/// Selected → Confirmed (revalidated at the agreed price) or PriceChanged (a new quote awaits the customer);
/// PriceChanged → Confirmed (quote accepted) or PriceChanged (quoted again); Confirmed → revalidated again before
/// booking; any bookable state → Expired (F-02) or SoldOut (F-03), which are terminal.
/// </summary>
internal enum SelectedOfferStatus
{
    Selected,
    Confirmed,
    PriceChanged,
    Expired,
    SoldOut,
}

internal enum AcceptPriceFailure
{
    /// <summary>The quote is not the current one: the price changed again, or there is nothing to accept.</summary>
    StaleQuote,
    OfferExpired,
    SoldOut,
}
