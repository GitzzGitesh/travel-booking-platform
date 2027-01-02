using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Integrations.Flights.Mock;

/// <summary>
/// Deterministic flight offers: the same criteria and clock always give the same offers, with no randomness.
/// Prices are in Tunisian dinars (TND, three decimals), the product owner's display currency for development and demos
/// (2026-10-10). That is not a charge-currency decision: Q5 and ADR 0006 still govern real charges.
/// The fictional carrier ZZ and fixed timetable are not real schedules; arrival times ignore time-zone differences.
/// Revalidation outcomes are chosen per offer by reserved test destinations (provider-integration.md: magic values),
/// so one running Api can show every scenario; any other destination revalidates unchanged.
/// </summary>
internal sealed partial class MockFlightProvider(IOptions<MockFlightProviderOptions> options, TimeProvider timeProvider) : IFlightProvider
{
    public const string ProviderId = "mock";
    private const string _carrier = "ZZ";

    // The codeshare partner that operates the middle departure of each day (a marketing/operating carrier difference).
    private const string _operatingPartner = "ZY";
    private static readonly TimeSpan _ticketingWindow = TimeSpan.FromHours(24);
    private static readonly CurrencyCode _currency = new("TND");
    private static readonly TimeSpan _offerLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _flightDuration = new(2, 15, 0);
    private static readonly TimeOnly[] _departureTimes = [new(7, 5), new(12, 40), new(18, 25)];

    public string Id => ProviderId;

    // What the mock actually does: deterministic search, revalidation, booking, ticketing and cancellation by our reference.
    public FlightProviderCapabilities Capabilities { get; } = new(
        AdapterStage.Mock,
        [
            ProviderOperation.Search, ProviderOperation.Revalidate, ProviderOperation.Book, ProviderOperation.RetrieveBooking,
            ProviderOperation.IssueTickets, ProviderOperation.CancelBooking, ProviderOperation.QuoteCancellation,
            ProviderOperation.SearchDateFares, ProviderOperation.ListAddOns,
        ],
        new Dictionary<FlightCapability, CapabilityDeclaration>
        {
            [FlightCapability.Search] = new(CapabilitySupport.Supported),
            [FlightCapability.OneWay] = new(CapabilitySupport.Supported),
            [FlightCapability.RoundTrip] = new(CapabilitySupport.Supported),
            [FlightCapability.MultiCity] = new(CapabilitySupport.Unsupported),
            [FlightCapability.PassengerTypes] = new(CapabilitySupport.Supported, "Adults, children, infants on lap"),
            [FlightCapability.CabinSelection] = new(CapabilitySupport.Supported),
            [FlightCapability.Baggage] = new(CapabilitySupport.Supported),
            [FlightCapability.FareConditions] = new(CapabilitySupport.Supported),
            [FlightCapability.BrandedFares] = new(CapabilitySupport.Supported, "Three fare families on every flight: Saver, Flexi and Refundable Plus"),
            [FlightCapability.Revalidation] = new(CapabilitySupport.Supported),
            [FlightCapability.Booking] = new(CapabilitySupport.Supported),
            [FlightCapability.BookingLookupByOwnReference] = new(CapabilitySupport.Supported),
            [FlightCapability.BookingLookupBySupplierReference] = new(CapabilitySupport.Unsupported),
            [FlightCapability.IdempotentBookingByOwnReference] = new(CapabilitySupport.Supported),
            [FlightCapability.Cancellation] = new(CapabilitySupport.Supported, "Unticketed: cancelled; ticketed the same UTC day: voided (full refund); later: refunded as the fare's own cancellation penalties say; quoted on request"),
            [FlightCapability.Refunds] = new(CapabilitySupport.Unsupported),
            [FlightCapability.Exchanges] = new(CapabilitySupport.Unsupported),
            [FlightCapability.ScheduleChangeNotifications] = new(CapabilitySupport.Unsupported),
            [FlightCapability.Ticketing] = new(CapabilitySupport.Supported, "Issued on request, within 24 hours of booking"),
            [FlightCapability.Ancillaries] = new(CapabilitySupport.RequiresConfirmation, "Offered and priced; booking them is not built"),
            [FlightCapability.SeatSelection] = new(CapabilitySupport.RequiresConfirmation, "Seat maps and prices; booking a seat is not built"),
            [FlightCapability.RequestedCurrency] = new(CapabilitySupport.Unsupported, "Always prices in TND (the development display currency)"),
            [FlightCapability.MarketCoverage] = new(CapabilitySupport.Supported, "Any airport pair (synthetic)"),
        });

    public Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = options.Value.Scenario switch
        {
            MockFlightScenario.Success => Result<FlightSearchResult, ProviderError>.Success(new FlightSearchResult(CreateOffers(criteria))),
            MockFlightScenario.NoResults => Result<FlightSearchResult, ProviderError>.Success(new FlightSearchResult([])),
            MockFlightScenario.Unavailable => Failure(ProviderErrorKind.Unavailable, "Mock provider unavailable (scenario)."),
            MockFlightScenario.RateLimited => Failure(ProviderErrorKind.RateLimited, "Mock provider rate limited (scenario)."),
            _ => throw new InvalidOperationException($"Unknown mock scenario {options.Value.Scenario}."),
        };

        return Task.FromResult(result);
    }

    public Task<Result<IReadOnlyList<FlightDateFare>, ProviderError>> SearchDateFaresAsync(
        FlightSearchCriteria criteria, IReadOnlyList<DateOnly> departureDates, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<IReadOnlyList<FlightDateFare>, ProviderError>.Failure(failure));
        }

        // The very offers a search for that date returns, so the calendar and the search never disagree.
        IReadOnlyList<FlightDateFare> fares = options.Value.Scenario is MockFlightScenario.NoResults ? [] :
        [
            .. departureDates.Where(date => criteria.ReturnDate is not { } back || date <= back).Select(date => new FlightDateFare(
                date,
                CreateOffers(new FlightSearchCriteria(criteria.Origin, criteria.Destination, date, criteria.ReturnDate, criteria.Passengers, criteria.Cabin))
                    .MinBy(offer => offer.TotalPrice.Amount)!)),
        ];
        return Task.FromResult(Result<IReadOnlyList<FlightDateFare>, ProviderError>.Success(fares));
    }

    public Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightOffer, ProviderError>.Failure(failure));
        }

        var current = Reprice(offer, out _);
        return Task.FromResult(current);
    }

    public Task<Result<FlightAddOns, ProviderError>> ListAddOnsAsync(ProviderOfferRef offer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightAddOns, ProviderError>.Failure(failure));
        }

        var current = Reprice(offer, out _);
        return Task.FromResult(current.IsSuccess
            ? Result<FlightAddOns, ProviderError>.Success(MockAddOns.For(current.Value))
            : Result<FlightAddOns, ProviderError>.Failure(current.Error));
    }

    public Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails details, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // "Unavailable" here means the details certainly was not processed (circuit open): nothing is booked.
        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(BookingFailure(failure.Kind, failure.Message));
        }

        // Idempotent by our reference, as a supplier with client-reference support is: never a second booking.
        if (_bookings.TryGetValue(details.ClientReference.Value, out var existing))
        {
            return Task.FromResult(Result<FlightBookingConfirmation, ProviderError>.Success(existing.Confirmation));
        }

        var current = Reprice(details.Offer, out var criteria);
        if (!current.IsSuccess)
        {
            return Task.FromResult(BookingFailure(current.Error.Kind, current.Error.Message));
        }

        if (!MatchesPassengerMix(details.Passengers, criteria!.Passengers))
        {
            return Task.FromResult(BookingFailure(ProviderErrorKind.InvalidRequest, "Passengers do not match the offer's passenger mix."));
        }

        if (current.Value.TotalPrice != details.ExpectedTotalPrice)
        {
            return Task.FromResult(BookingFailure(ProviderErrorKind.PriceChanged, "Mock offer price differs from the expected price."));
        }

        // Booked unticketed, with a ticketing deadline, as a GDS booking is (ADR 0036): tickets come from IssueTicketsAsync.
        var confirmation = new FlightBookingConfirmation(
            details.ClientReference,
            new ProviderBookingRef(ProviderId, Locator(details.ClientReference)),
            current.Value.TotalPrice,
            TicketingStatus.Pending,
            TicketingDeadline: timeProvider.GetUtcNow() + _ticketingWindow);
        var names = details.Passengers.Select(p => p.FamilyName.ToUpperInvariant()).ToList();
        var stored = new MockBooking(confirmation, names.FirstOrDefault(MockBookingScenarios.AfterBooking.Contains), details.Passengers.Count, null)
        {
            Penalties = current.Value.Fare.Penalties,
            DepartsAt = new DateTimeOffset(current.Value.Slices[0].Segments[0].DepartureLocal, TimeSpan.Zero), // a mock simplification: no time zones
        };
        var result = names.FirstOrDefault(MockBookingScenarios.All.Contains) switch
        {
            MockBookingScenarios.RejectedFamilyName => BookingFailure(ProviderErrorKind.Rejected, "Mock booking rejected (scenario)."),
            MockBookingScenarios.TimeoutNotBookedFamilyName => BookingFailure(ProviderErrorKind.Unknown, "Mock booking timed out; nothing was booked (scenario)."),
            MockBookingScenarios.TimeoutBookedFamilyName => Store(stored, BookingFailure(ProviderErrorKind.Unknown, "Mock booking timed out after booking (scenario).")),
            _ => Store(stored, Result<FlightBookingConfirmation, ProviderError>.Success(confirmation)),
        };

        return Task.FromResult(result);
    }

    public Task<Result<FlightTicketingConfirmation, ProviderError>> IssueTicketsAsync(FlightTicketingDetails request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightTicketingConfirmation, ProviderError>.Failure(failure));
        }

        lock (_gate)
        {
            if (!_bookings.TryGetValue(request.ClientReference.Value, out var booking) || booking.Confirmation.Booking != request.Booking)
            {
                return Task.FromResult(TicketingFailure(ProviderErrorKind.InvalidRequest, "No such mock booking."));
            }

            // At most one issue per booking: a repeat returns the tickets already issued.
            if (booking.Confirmation.Ticketing is TicketingStatus.Issued)
            {
                return Task.FromResult(Tickets(booking));
            }

            if (booking.Confirmation.State is FlightBookingState.Cancelled)
            {
                return Task.FromResult(TicketingFailure(ProviderErrorKind.Rejected, "Mock booking is cancelled."));
            }

            if (booking.Confirmation.TotalPrice.Currency != request.MaximumTotalPrice.Currency
                || booking.Confirmation.TotalPrice.Amount > request.MaximumTotalPrice.Amount)
            {
                return Task.FromResult(TicketingFailure(ProviderErrorKind.PriceChanged, "Mock booking price is above the agreed price."));
            }

            switch (booking.Scenario)
            {
                case MockBookingScenarios.TicketingRejectedFamilyName:
                    return Task.FromResult(TicketingFailure(ProviderErrorKind.Rejected, "Mock ticketing rejected (scenario)."));
                case MockBookingScenarios.TicketingTimeoutNotIssuedFamilyName:
                    return Task.FromResult(TicketingFailure(ProviderErrorKind.Unknown, "Mock ticketing timed out; nothing was issued (scenario)."));
            }

            var issued = Issue(booking);
            _bookings[request.ClientReference.Value] = issued;
            return Task.FromResult(booking.Scenario is MockBookingScenarios.TicketingTimeoutIssuedFamilyName
                ? TicketingFailure(ProviderErrorKind.Unknown, "Mock ticketing timed out after issuing (scenario).")
                : Tickets(issued));
        }
    }

    public Task<Result<FlightCancellationConfirmation, ProviderError>> CancelBookingAsync(FlightCancellationDetails request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightCancellationConfirmation, ProviderError>.Failure(failure));
        }

        lock (_gate)
        {
            if (!_bookings.TryGetValue(request.ClientReference.Value, out var booking) || booking.Confirmation.Booking != request.Booking)
            {
                return Task.FromResult(Result<FlightCancellationConfirmation, ProviderError>.Failure(new ProviderError(ProviderErrorKind.InvalidRequest, "No such mock booking.")));
            }

            if (booking.Cancellation is null && booking.Scenario is MockBookingScenarios.CancelRefusedFamilyName)
            {
                return Task.FromResult(Result<FlightCancellationConfirmation, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Rejected, "Mock cancellation refused (scenario).")));
            }

            // Idempotent by our reference: a repeat returns the same cancellation.
            var cancelled = booking.Cancellation is null ? Cancel(booking) : booking;
            _bookings[request.ClientReference.Value] = cancelled;
            return Task.FromResult(booking.Scenario is MockBookingScenarios.CancelTimeoutFamilyName && booking.Cancellation is null
                ? Result<FlightCancellationConfirmation, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "Mock cancellation timed out after cancelling (scenario)."))
                : Result<FlightCancellationConfirmation, ProviderError>.Success(cancelled.Cancellation!));
        }
    }

    public Task<Result<FlightCancellationQuote, ProviderError>> QuoteCancellationAsync(FlightCancellationDetails request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightCancellationQuote, ProviderError>.Failure(failure));
        }

        // A read: the same rules as the cancellation itself, changing nothing.
        if (!_bookings.TryGetValue(request.ClientReference.Value, out var booking) || booking.Confirmation.Booking != request.Booking
            || booking.Confirmation.State is FlightBookingState.Cancelled)
        {
            return Task.FromResult(Result<FlightCancellationQuote, ProviderError>.Failure(new ProviderError(ProviderErrorKind.InvalidRequest, "No such active mock booking.")));
        }

        var terms = Terms(booking);
        return Task.FromResult(Result<FlightCancellationQuote, ProviderError>.Success(new FlightCancellationQuote(terms.Kind, terms.SupplierRefund)));
    }

    public Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ConfiguredFailure() is { } failure)
        {
            return Task.FromResult(Result<FlightBookingLookup, ProviderError>.Failure(failure));
        }

        _bookings.TryGetValue(clientReference.Value, out var booking);
        return Task.FromResult(Result<FlightBookingLookup, ProviderError>.Success(
            new FlightBookingLookup(booking is null ? null : booking.Confirmation with { Cancellation = booking.Cancellation })));
    }

    // Bookings made by this mock, by our reference. In memory: they last as long as the process (Development only).
    private readonly ConcurrentDictionary<string, MockBooking> _bookings = new(StringComparer.Ordinal);

    // Ticketing and cancellation change a stored booking: one at a time, so a parallel repeat sees the first one's result.
    private readonly Lock _gate = new();

    // One booking per reference even under parallel requests: the first stored booking wins and is returned.
    private Result<FlightBookingConfirmation, ProviderError> Store(MockBooking booking, Result<FlightBookingConfirmation, ProviderError> result)
    {
        var stored = _bookings.GetOrAdd(booking.Confirmation.ClientReference.Value, booking);
        return result.IsSuccess ? Result<FlightBookingConfirmation, ProviderError>.Success(stored.Confirmation) : result;
    }

    // Deterministic 13-digit ticket numbers (the fictional airline prefix 999), one per passenger.
    private MockBooking Issue(MockBooking booking)
    {
        var seed = StableHash(booking.Confirmation.ClientReference.Value) % 1_000_000_000L;
        var numbers = Enumerable.Range(0, booking.Passengers)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"999{(seed * 10) + i:D10}"))
            .ToList();
        return booking with
        {
            Confirmation = booking.Confirmation with { Ticketing = TicketingStatus.Issued, TicketNumbers = numbers },
            IssuedOn = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime),
        };
    }

    // Unticketed: cancelled, nothing charged (no refund stated). Ticketed the same UTC day: voided, refunded in full.
    // Later: refunded as the fare's own cancellation penalties say (ADR 0056), or with no amount stated (scenario).
    private (FlightCancellationKind Kind, Money? SupplierRefund) Terms(MockBooking booking)
    {
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var total = booking.Confirmation.TotalPrice;
        return booking.IssuedOn switch
        {
            null => (FlightCancellationKind.BookingCancelled, null),
            _ when booking.Scenario is MockBookingScenarios.CancelRefundUnstatedFamilyName => (FlightCancellationKind.TicketsRefunded, null),
            { } issued when issued == today => (FlightCancellationKind.TicketsVoided, total),
            _ => (FlightCancellationKind.TicketsRefunded, RefundNow(booking, total)),
        };
    }

    private Money RefundNow(MockBooking booking, Money total)
    {
        var hoursLeft = (booking.DepartsAt - timeProvider.GetUtcNow()).TotalHours;
        var period = booking.Penalties.First(p => p.Kind is FarePenaltyKind.Cancellation && (p.UntilHoursBeforeDeparture is not { } until || hoursLeft >= until));
        return period.Allowance switch
        {
            FareAllowance.Free => total,
            FareAllowance.AllowedWithFee => total with { Amount = total.Amount - period.Fee!.Value.Amount },
            _ => total with { Amount = 0m },
        };
    }

    private MockBooking Cancel(MockBooking booking)
    {
        var confirmation = booking.Confirmation;
        var (kind, refund) = Terms(booking);
        return booking with
        {
            Confirmation = confirmation with { State = FlightBookingState.Cancelled },
            Cancellation = new FlightCancellationConfirmation(confirmation.ClientReference, confirmation.Booking, kind, refund),
        };
    }

    private static Result<FlightTicketingConfirmation, ProviderError> Tickets(MockBooking booking) =>
        Result<FlightTicketingConfirmation, ProviderError>.Success(
            new FlightTicketingConfirmation(booking.Confirmation.ClientReference, booking.Confirmation.Booking, booking.Confirmation.TicketNumbers ?? []));

    private static Result<FlightTicketingConfirmation, ProviderError> TicketingFailure(ProviderErrorKind kind, string message) =>
        Result<FlightTicketingConfirmation, ProviderError>.Failure(new ProviderError(kind, message));

    /// <param name="Scenario">The after-booking scenario its passengers' family names select, if any.</param>
    /// <param name="IssuedOn">The UTC day the tickets were issued; null while unticketed.</param>
    private sealed record MockBooking(FlightBookingConfirmation Confirmation, string? Scenario, int Passengers, DateOnly? IssuedOn)
    {
        public FlightCancellationConfirmation? Cancellation { get; init; }

        public required IReadOnlyList<FarePenalty> Penalties { get; init; }

        public required DateTimeOffset DepartsAt { get; init; }
    }

    private ProviderError? ConfiguredFailure() => options.Value.Scenario switch
    {
        MockFlightScenario.Unavailable => new ProviderError(ProviderErrorKind.Unavailable, "Mock provider unavailable (scenario)."),
        MockFlightScenario.RateLimited => new ProviderError(ProviderErrorKind.RateLimited, "Mock provider rate limited (scenario)."),
        _ => null,
    };

    /// <summary>
    /// Stateless: the reference carries everything that prices the offer, so it is repriced exactly as searched; the
    /// reserved destinations then apply the revalidation scenarios (which also hold at booking time).
    /// </summary>
    private Result<FlightOffer, ProviderError> Reprice(ProviderOfferRef offer, out FlightSearchCriteria? criteria)
    {
        criteria = null;
        if (offer.ProviderId != ProviderId || !TryParseReference(offer.Value, out var parsed))
        {
            return RevalidationFailure(ProviderErrorKind.InvalidRequest, "Unrecognised mock offer reference.");
        }

        criteria = parsed;
        var current = CreateOffers(parsed).Single(o => o.Reference == offer);
        return parsed.Destination.Value switch
        {
            MockRevalidationScenarios.OfferExpiredDestination => RevalidationFailure(ProviderErrorKind.OfferExpired, "Mock offer expired (scenario)."),
            MockRevalidationScenarios.SoldOutDestination => RevalidationFailure(ProviderErrorKind.SoldOut, "Mock offer sold out (scenario)."),
            MockRevalidationScenarios.PriceChangedDestination => Result<FlightOffer, ProviderError>.Success(Repriced(current, MockRevalidationScenarios.PriceChangeFactor)),
            MockRevalidationScenarios.DocumentsRequiredDestination => Result<FlightOffer, ProviderError>.Success(current with { DocumentsRequired = true }),
            _ => Result<FlightOffer, ProviderError>.Success(current),
        };
    }

    private static bool MatchesPassengerMix(IReadOnlyList<FlightPassenger> passengers, PassengerMix mix) =>
        passengers.Count(p => p.Type == PassengerType.Adult) == mix.Adults
        && passengers.Count(p => p.Type == PassengerType.Child) == mix.Children
        && passengers.Count(p => p.Type == PassengerType.Infant) == mix.Infants;

    // A deterministic six-character locator, like a PNR: the same reference always gets the same locator.
    private static string Locator(ClientReference reference)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var seed = (uint)StableHash(reference.Value);
        return string.Concat(Enumerable.Range(0, 6).Select(i => alphabet[(int)((seed >> (i * 5)) % (uint)alphabet.Length)]));
    }

    private static Result<FlightBookingConfirmation, ProviderError> BookingFailure(ProviderErrorKind kind, string message) =>
        Result<FlightBookingConfirmation, ProviderError>.Failure(new ProviderError(kind, message));

    private List<FlightOffer> CreateOffers(FlightSearchCriteria criteria)
    {
        var expiresAt = timeProvider.GetUtcNow() + _offerLifetime;
        var routeSeed = StableHash($"{criteria.Origin}{criteria.Destination}");
        var passengers = criteria.Passengers;

        // The day's flights at their lowest fare first, then the same flights in each higher fare family.
        return _families.SelectMany(family => _departureTimes.Select((time, index) =>
        {
            var outbound = Slice(criteria.Origin, criteria.Destination, criteria.DepartureDate, time, routeSeed, index);
            // The same day, the return is the next departure; the last flight of the day has none later, and pairs with itself:
            // an itinerary nobody can fly, which a supplier must never get us to sell (F-161).
            var back = criteria.ReturnDate == criteria.DepartureDate ? Math.Min(index + 1, _departureTimes.Length - 1) : index;
            IReadOnlyList<FlightSlice> slices = criteria.ReturnDate is { } returnDate
                ? [outbound, Slice(criteria.Destination, criteria.Origin, returnDate, _departureTimes[back], routeSeed + 500, back)]
                : [outbound];

            var fare = FarePerSeat(criteria.Cabin, routeSeed, index, criteria.DepartureDate, family) * slices.Count;
            var breakdown = Breakdown(passengers, fare);

            // Everything that determines the price is in the reference, so a later revalidate can reprice it statelessly.
            var reference = new ProviderOfferRef(
                ProviderId,
                $"mock-{index}-{criteria.Origin}{criteria.Destination}-{criteria.DepartureDate:yyyyMMdd}-{criteria.ReturnDate:yyyyMMdd}-{criteria.Cabin}-{passengers.Adults}A{passengers.Children}C{passengers.Infants}I{family.ReferenceSuffix}");

            return new FlightOffer(reference, breakdown.Total, expiresAt, [.. slices.Select(slice => WithFareBasis(slice, family, index))])
            {
                Fare = new FlightFare
                {
                    PriceBreakdown = breakdown,
                    ValidatingCarrier = _carrier,
                    Family = family.Family,
                    Baggage = family.Baggage,
                    SeatSelection = family.Seat,
                    Meal = family.Meal,
                    Conditions = family.Conditions,
                    Penalties = Penalties(family, breakdown),
                    TicketingDeadline = timeProvider.GetUtcNow() + _ticketingWindow,
                },
            };
        })).ToList();
    }

    /// <summary>One period of a family's rules: until so many hours before departure, a share of the total or an amount per seat.</summary>
    private sealed record PenaltyRule(FarePenaltyKind Kind, int? UntilHours, FareAllowance Allowance, decimal ShareOfTotal = 0m, decimal PerSeat = 0m);

    /// <param name="ReferenceSuffix">In the offer's reference, so it is repriced as the same family; none for the lowest fare.</param>
    /// <param name="Uplift">Above the lowest fare, per seat and journey, in economy.</param>
    private sealed record MockFamily(
        FareFamily Family, string ReferenceSuffix, decimal Uplift, BaggageAllowance Baggage, FareInclusion Seat, FareInclusion Meal,
        FareConditions Conditions, IReadOnlyList<PenaltyRule> Rules);

    // Fare families as a GDS sells them (ADR 0056). Fictional test data: no airline's real rules.
    private static readonly MockFamily[] _families =
    [
        new(new("SAVER", "Saver"), "", 0m, new(0, 1, null, 7), FareInclusion.ForAFee, FareInclusion.ForAFee, new(FareAllowance.NotAllowed, FareAllowance.AllowedWithFee),
        [
            new(FarePenaltyKind.Cancellation, null, FareAllowance.NotAllowed),
            new(FarePenaltyKind.Change, 72, FareAllowance.AllowedWithFee, PerSeat: 60m),
            new(FarePenaltyKind.Change, 24, FareAllowance.AllowedWithFee, PerSeat: 120m),
            new(FarePenaltyKind.Change, null, FareAllowance.NotAllowed),
        ]),
        new(new("FLEXI", "Flexi"), "-FLEX", 35m, new(1, 1, 23, 8), FareInclusion.Included, FareInclusion.Included, new(FareAllowance.AllowedWithFee, FareAllowance.AllowedWithFee),
        [
            new(FarePenaltyKind.Cancellation, 24, FareAllowance.AllowedWithFee, ShareOfTotal: 0.20m),
            new(FarePenaltyKind.Cancellation, 3, FareAllowance.AllowedWithFee, ShareOfTotal: 0.50m),
            new(FarePenaltyKind.Cancellation, null, FareAllowance.NotAllowed),
            new(FarePenaltyKind.Change, 24, FareAllowance.Free),
            new(FarePenaltyKind.Change, 3, FareAllowance.AllowedWithFee, PerSeat: 40m),
            new(FarePenaltyKind.Change, null, FareAllowance.NotAllowed),
        ]),
        new(new("PLUS", "Refundable Plus"), "-PLUS", 80m, new(2, 1, 23, 8), FareInclusion.Included, FareInclusion.Included, new(FareAllowance.Free, FareAllowance.Free),
        [
            new(FarePenaltyKind.Cancellation, 0, FareAllowance.Free),
            new(FarePenaltyKind.Cancellation, null, FareAllowance.NotAllowed),
            new(FarePenaltyKind.Change, 0, FareAllowance.Free),
            new(FarePenaltyKind.Change, null, FareAllowance.NotAllowed),
        ]),
    ];

    private static IReadOnlyList<FarePenalty> Penalties(MockFamily family, FlightPriceBreakdown breakdown)
    {
        var seats = breakdown.Passengers.Where(p => p.Type is not PassengerType.Infant).Sum(p => p.Count);
        return
        [
            .. family.Rules.Select(rule => new FarePenalty(rule.Kind, rule.UntilHours, rule.Allowance, rule.Allowance is FareAllowance.AllowedWithFee
                ? new Money(decimal.Round((breakdown.Total.Amount * rule.ShareOfTotal) + (rule.PerSeat * seats), 3), _currency)
                : null)),
        ];
    }

    private static FlightSlice WithFareBasis(FlightSlice slice, MockFamily family, int index) =>
        new([.. slice.Segments.Select(s => s with { FareBasis = $"{"BMF"[index]}{index}{family.Family.Code}" })]);

    // Adults and children pay the seat fare, infants a tenth of it; taxes and fees are 15% of each (rounded to the cent).
    private static FlightPriceBreakdown Breakdown(PassengerMix passengers, decimal seatFare)
    {
        var fares = new List<PassengerFare> { Fare(PassengerType.Adult, passengers.Adults, seatFare) };
        if (passengers.Children > 0)
        {
            fares.Add(Fare(PassengerType.Child, passengers.Children, seatFare));
        }

        if (passengers.Infants > 0)
        {
            fares.Add(Fare(PassengerType.Infant, passengers.Infants, seatFare * 0.1m));
        }

        return new FlightPriceBreakdown(fares);
    }

    private static PassengerFare Fare(PassengerType type, int count, decimal perPassenger)
    {
        var taxes = decimal.Round(perPassenger * 0.15m, 2);
        return new PassengerFare(type, count, new Money(perPassenger - taxes, _currency), new Money(taxes, _currency));
    }

    // A changed price, as a supplier would quote it: every passenger's fare rescaled, and the total their sum.
    private static FlightOffer Repriced(FlightOffer offer, decimal factor)
    {
        var breakdown = new FlightPriceBreakdown([.. offer.Fare.PriceBreakdown!.Passengers.Select(p => new PassengerFare(
            p.Type,
            p.Count,
            new Money(decimal.Round(p.BaseFare.Amount * factor, 2), p.BaseFare.Currency),
            new Money(decimal.Round(p.TaxesAndFees.Amount * factor, 2), p.TaxesAndFees.Currency)))]);
        var penalties = Penalties(_families.Single(f => f.Family == offer.Fare.Family), breakdown);
        return new FlightOffer(offer.Reference, breakdown.Total, offer.ExpiresAt, offer.Slices)
        {
            Fare = offer.Fare with { PriceBreakdown = breakdown, Penalties = penalties },
        };
    }

    private FlightSlice Slice(AirportCode from, AirportCode to, DateOnly date, TimeOnly time, int routeSeed, int index)
    {
        var departure = date.ToDateTime(time, DateTimeKind.Unspecified);
        var flightNumber = $"{_carrier}{100 + ((routeSeed + (index * 7)) % 900)}";
        // Arrival is departure plus the flying time on the same clock: a mock simplification. It states its flying time,
        // so displayed durations are right; a real supplier gives both local times correctly.
        return new FlightSlice([new FlightSegment(_carrier, flightNumber, from, to, departure, departure + _flightDuration)
        {
            OperatingCarrier = index == 1 ? _operatingPartner : null,
            Duration = _flightDuration,
        }]);
    }

    private static decimal FarePerSeat(CabinClass cabin, int routeSeed, int index, DateOnly departure, MockFamily family)
    {
        // Fares differ from day to day, so a fare calendar has something to say.
        var baseFare = 80m + (routeSeed % 60) + (index * 25m) + (departure.DayNumber * 3 % 7 * 4m) + family.Uplift;
        return baseFare * cabin switch
        {
            CabinClass.PremiumEconomy => 1.6m,
            CabinClass.Business => 3m,
            CabinClass.First => 5m,
            _ => 1m,
        };
    }

    // string.GetHashCode is randomised per process; this is stable across runs and machines.
    internal static int StableHash(string value) => value.Aggregate(17, (hash, c) => unchecked((hash * 31) + c)) & int.MaxValue;

    private static bool TryParseReference(string value, out FlightSearchCriteria criteria)
    {
        criteria = null!;
        var match = ReferencePattern().Match(value);
        if (!match.Success || !Enum.TryParse<CabinClass>(match.Groups["cabin"].Value, out var cabin))
        {
            return false;
        }

        try
        {
            criteria = new FlightSearchCriteria(
                new AirportCode(match.Groups["from"].Value),
                new AirportCode(match.Groups["to"].Value),
                ParseDate(match.Groups["out"].Value),
                match.Groups["back"].Success ? ParseDate(match.Groups["back"].Value) : null,
                new PassengerMix(Count(match, "a"), Count(match, "c"), Count(match, "i")),
                cabin);
            return Count(match, "index") < _departureTimes.Length;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return false;
        }
    }

    private static DateOnly ParseDate(string value) => DateOnly.ParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture);

    private static int Count(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    // The reference format written by CreateOffers.
    [GeneratedRegex(@"^mock-(?<index>\d)-(?<from>[A-Z]{3})(?<to>[A-Z]{3})-(?<out>\d{8})-(?<back>\d{8})?-(?<cabin>[A-Za-z]+)-(?<a>\d)A(?<c>\d)C(?<i>\d)I(-FLEX|-PLUS)?$")]
    private static partial Regex ReferencePattern();

    private static Result<FlightOffer, ProviderError> RevalidationFailure(ProviderErrorKind kind, string message) =>
        Result<FlightOffer, ProviderError>.Failure(new ProviderError(kind, message));

    private static Result<FlightSearchResult, ProviderError> Failure(ProviderErrorKind kind, string message) =>
        Result<FlightSearchResult, ProviderError>.Failure(new ProviderError(kind, message));
}
