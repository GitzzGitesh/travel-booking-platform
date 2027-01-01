using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Endpoints;

/// <summary>Why a staff member checks a booking in review: a ticket reference or a short note, never personal data.</summary>
public sealed class BookingReviewCheckRequest
{
    [Required]
    [StringLength(CheckBookingReview.MaxReasonLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// A staff outcome for a booking in review (ADR 0025), with a ticket reference. <c>supplierReference</c> is the supplier
/// desk's cancellation reference (for <c>CancelledAtSupplier</c>). Accepting needs both confirmations, given by the person
/// who compared the supplier's booking with the order: the same travellers and flights, at no more than the agreed price.
/// </summary>
public sealed class BookingReviewOutcomeRequest
{
    [Required]
    public BookingReviewOutcome? Outcome { get; init; }

    [StringLength(CheckBookingReview.MaxReasonLength, MinimumLength = 3)]
    public string? SupplierReference { get; init; }

    public bool SameTravellersAndFlights { get; init; }

    public bool PriceNotAboveAgreed { get; init; }

    [Required]
    [StringLength(CheckBookingReview.MaxReasonLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>ADR 0040: why staff cancel a late flight booking at the supplier: a ticket reference, never personal data.</summary>
public sealed class LateBookingCancellationRequest
{
    [Required]
    [StringLength(CheckBookingReview.MaxReasonLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// Orders for operations staff (ADR 0022). Thin: the staff id comes from the validated staff token only. Staff see our
/// ids, statuses, amounts, supplier references and the timeline, never travellers' personal data (that stays in Customers).
/// </summary>
internal static class AdminOrderEndpoints
{
    public const int MaxPageSize = 50;

    private static readonly OrderItemStatus[] _queues =
        [OrderItemStatus.ManualReview, OrderItemStatus.PendingConfirmation, OrderItemStatus.Booking, OrderItemStatus.CancellationPending];

    public const int MaxSearchResults = 20;

    /// <summary>BO-1: the longest created-date range one search may cover.</summary>
    public const int MaxSearchDays = 92;

    /// <summary>
    /// QA BUG-004 and BO-1: finds orders by what staff have in hand: a supplier booking reference (a PNR, a hotel
    /// confirmation number) or our order id (<c>q</c>), a ticket number, a traveller's surname (with <c>customers.read</c>),
    /// a created-date range (UTC days, at most <see cref="MaxSearchDays"/>), an item status and a product. At least one of
    /// <c>q</c>, ticket number, surname or created-from is required, so a search is never an unbounded scan. Newest first;
    /// the cursor is the last order's creation time (ticks) and id. The terms are never logged.
    /// </summary>
    public static async Task<Results<Ok<AdminOrderSearchPage>, ProblemHttpResult>> Search(
        OperationsOrderSearch search, ClaimsPrincipal user, TimeProvider timeProvider, CancellationToken cancellationToken,
        string? q = null, string? ticketNumber = null, string? surname = null, string? createdFrom = null, string? createdTo = null,
        string? itemStatus = null, string? product = null, int limit = MaxSearchResults, string? cursor = null)
    {
        var term = q?.Trim();
        if (term is not null && (term is not { Length: >= 3 and <= 100 } || !term.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", "Search by a booking reference or an order id (3 to 100 letters, digits or hyphens).");
        }

        // A ticket number as printed (airline code, hyphen, serial: 999-1234567890) or as a supplier returns it: compared
        // without its hyphens and spaces, on both sides.
        var ticket = ticketNumber?.Trim();
        if (ticket is not null && (ticket.Length > 20 || !ticket.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or ' ')
            || (ticket = OrderSearchCriteria.NormaliseTicketNumber(ticket)).Length < 3))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", "A ticket number is 3 to 20 letters, digits, hyphens or spaces.");
        }

        var name = surname?.Trim();
        if (name is not null && (name is not { Length: >= 2 and <= 60 } || !name.All(c => char.IsAsciiLetter(c) || c is ' ' or '-' or '\'') || !name.Any(char.IsAsciiLetter)))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", "A surname is 2 to 60 letters, spaces, hyphens or apostrophes.");
        }

        DateOnly? from = null, to = null;
        if (createdFrom is not null || createdTo is not null)
        {
            if (createdFrom is null || !TryParseDay(createdFrom, out var start) || (createdTo is not null && !TryParseDay(createdTo, out _)))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-date-range", "createdFrom (and createdTo) are UTC days, yyyy-MM-dd; createdTo needs createdFrom.");
            }

            var end = createdTo is not null && TryParseDay(createdTo, out var given) ? given : DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
            if (end < start || end.DayNumber - start.DayNumber >= MaxSearchDays)
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-date-range", $"createdTo is on or after createdFrom, at most {MaxSearchDays} days in all.");
            }

            (from, to) = (start, end);
        }

        if (term is null && ticket is null && name is null && from is null)
        {
            return Problem(StatusCodes.Status400BadRequest, "search-criteria-required",
                "Search by a booking reference or order id, a ticket number, a surname or a created date.");
        }

        OrderItemStatus? status = null;
        if (itemStatus is not null)
        {
            if (!Enum.TryParse<OrderItemStatus>(itemStatus, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed) || int.TryParse(itemStatus, out _))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-query", $"itemStatus is one of {string.Join(", ", Enum.GetNames<OrderItemStatus>())}.");
            }

            status = parsed;
        }

        OrderProduct? kind = null;
        if (product is not null)
        {
            if (!Enum.TryParse<OrderProduct>(product, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed) || int.TryParse(product, out _))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-query", "product is Flight or Hotel.");
            }

            kind = parsed;
        }

        if (limit is < 1 or > MaxPageSize)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", $"limit is 1 to {MaxPageSize}.");
        }

        if (!TryParseCursor(cursor, out var before))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-cursor", "The cursor is not valid.");
        }

        Guid? orderId = term is not null && Guid.TryParse(term, out var id) ? id : null;
        var criteria = new OrderSearchCriteria(orderId is null ? term : null, orderId, ticket, name, from, to, status, kind, before, limit);
        var result = await search.SearchAsync(criteria, user.StaffId()!, user.HasPermission(StaffPermissions.CustomersRead), cancellationToken);
        if (!result.IsSuccess)
        {
            return Problem(StatusCodes.Status403Forbidden, "customers-read-required", "Searching by a traveller's surname needs the customers.read permission.");
        }

        // A full page continues after its last order; a surname search that stopped early, after the last order it checked.
        var orders = result.Value.Orders;
        (DateTimeOffset CreatedAt, Guid Id)? last = orders.Count == limit ? (orders[^1].CreatedAt, orders[^1].Id) : result.Value.ResumeAfter;
        var next = last is { } at ? $"{at.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{at.Id:N}" : null;
        return TypedResults.Ok(new AdminOrderSearchPage([.. orders.Select(AdminOrderSummary.From)], next, result.Value.SurnameMatchesCapped));
    }

    /// <summary>BO-1, the dashboard: the queues' sizes; a count the caller may not list is null.</summary>
    public static async Task<Ok<OperationsQueueCounts>> QueueCounts(OperationsQueueCountsQuery query, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var counts = await query.GetAsync(
            user.HasPermission(StaffPermissions.RefundsRequest), user.HasPermission(StaffPermissions.RefundsApprove), user.HasPermission(StaffPermissions.OutboxRead),
            cancellationToken);
        return TypedResults.Ok(new OperationsQueueCounts(
            counts.Items.ManualReview, counts.Items.PendingConfirmation, counts.Items.Booking, counts.Items.CancellationPending, counts.Items.BookedAfterRelease,
            counts.OpenCancellationRequests, counts.RefundsAwaitingApproval, counts.OutboxDeadLetters));
    }

    private static bool TryParseDay(string value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static bool TryParseCursor(string? cursor, out (DateTimeOffset, Guid)? position)
    {
        position = null;
        if (cursor is null)
        {
            return true;
        }

        var parts = cursor.Split('_');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[1], "N", out var id))
        {
            return false;
        }

        position = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }

    /// <summary>ADR 0040: the queue of items found booked after they were concluded not booked, still undecided.</summary>
    public const string BookedAfterReleaseQueue = "BookedAfterRelease";

    // Oldest first; the cursor is the last order's creation time (ticks) and id. itemStatus: ManualReview (default),
    // PendingConfirmation, Booking, CancellationPending or BookedAfterRelease (ADR 0040).
    public static async Task<Results<Ok<AdminOrderPage>, ProblemHttpResult>> Queue(
        IOrderStore store, CancellationToken cancellationToken, string? itemStatus = null, int limit = 20, string? cursor = null)
    {
        var status = OrderItemStatus.ManualReview;
        var bookedAfterRelease = itemStatus == BookedAfterReleaseQueue;
        if ((itemStatus is not null && !bookedAfterRelease && (!Enum.TryParse(itemStatus, ignoreCase: false, out status) || !_queues.Contains(status)))
            || limit is < 1 or > MaxPageSize)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query",
                $"itemStatus is one of {string.Join(", ", _queues)}, {BookedAfterReleaseQueue}; limit is 1 to {MaxPageSize}.");
        }

        (DateTimeOffset, Guid)? after = null;
        if (cursor is not null)
        {
            var parts = cursor.Split('_');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[1], "N", out var id))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-cursor", "The cursor is not valid.");
            }

            after = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }

        var orders = bookedAfterRelease
            ? await store.FindBookedAfterReleaseAsync(after, limit, cancellationToken)
            : await store.FindWithItemStatusAsync(status, after, limit, cancellationToken);
        var next = orders.Count == limit ? $"{orders[^1].CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{orders[^1].Id:N}" : null;
        return TypedResults.Ok(new AdminOrderPage([.. orders.Select(AdminOrderSummary.From)], next));
    }

    public static async Task<Results<Ok<AdminOrderDetail>, NotFound>> Get(
        Guid orderId, OperationsOrderDetailsQuery query, CancellationToken cancellationToken) =>
        await query.GetAsync(orderId, cancellationToken) is { } details
            ? TypedResults.Ok(AdminOrderDetail.From(details.Order, details.Cancellation, [.. details.Stays.Select(s => AdminHotelStay.From(s.Item, s.Stay))], details.StaffNames))
            : TypedResults.NotFound();

    public static async Task<Results<Ok<BookingReviewCheckResponse>, ProblemHttpResult>> CheckReview(
        Guid orderId, Guid itemId, BookingReviewCheckRequest request, ClaimsPrincipal user, HttpContext http,
        ResolveBookingReviewHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new CheckBookingReview(orderId, itemId, user.StaffId()!, request.Reason!, AuditSources.From(http)), cancellationToken);
        if (result.IsSuccess && result.Value.AlreadySettled)
        {
            // A repeat (or settled meanwhile): nothing was done; the current status tells the caller where it stands.
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: "not-in-review", title: "This booking is not in manual review.",
                extensions: new Dictionary<string, object?> { ["itemStatus"] = result.Value.Status.ToString() });
        }

        return result.IsSuccess
            ? TypedResults.Ok(new BookingReviewCheckResponse(result.Value.OrderId, result.Value.ItemId, result.Value.Status.ToString(), result.Value.Resolved))
            : result.Error switch
            {
                BookingReviewFailure.NotFound => Problem(StatusCodes.Status404NotFound, "order-item-not-found", "This order item was not found."),
                BookingReviewFailure.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "The order changed at the same time. Check again."),
                _ => Problem(StatusCodes.Status400BadRequest, "invalid-request", "Give a ticket reference (3 to 200 letters, digits, spaces or . _ : / # -)."),
            };
    }

    public static async Task<Results<Ok<BookingReviewCheckResponse>, ProblemHttpResult>> RecordOutcome(
        Guid orderId, Guid itemId, BookingReviewOutcomeRequest request, ClaimsPrincipal user, HttpContext http,
        ResolveBookingReviewHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.RecordOutcomeAsync(
            new RecordBookingReviewOutcome(orderId, itemId, request.Outcome!.Value, request.SupplierReference, request.SameTravellersAndFlights,
                request.PriceNotAboveAgreed, user.StaffId()!, request.Reason!, AuditSources.From(http)),
            cancellationToken);
        if (result.IsSuccess && result.Value.AlreadySettled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: "not-in-review", title: "This booking is not in manual review.",
                extensions: new Dictionary<string, object?> { ["itemStatus"] = result.Value.Status.ToString() });
        }

        return result.IsSuccess
            ? TypedResults.Ok(new BookingReviewCheckResponse(result.Value.OrderId, result.Value.ItemId, result.Value.Status.ToString(), result.Value.Resolved))
            : result.Error switch
            {
                BookingReviewFailure.NotFound => Problem(StatusCodes.Status404NotFound, "order-item-not-found", "This order item was not found."),
                BookingReviewFailure.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "The order changed at the same time. Check again."),
                BookingReviewFailure.NoSupplierBookingSeen => Problem(StatusCodes.Status409Conflict, "no-supplier-booking-seen",
                    "No supplier booking was seen under our reference for this item: there is nothing to accept or cancel. Check it with the supplier instead."),
                BookingReviewFailure.HoldReleased => Problem(StatusCodes.Status409Conflict, "hold-released",
                    "This booking was found after the payment hold was released: it cannot be accepted. Cancel it at the supplier."),
                BookingReviewFailure.SupplierCancelFirst => Problem(StatusCodes.Status409Conflict, "supplier-cancel-first",
                    "Cancel this flight through the supplier first; a desk cancellation is recorded only after the supplier refused."),
                _ => Problem(StatusCodes.Status400BadRequest, "invalid-request",
                    "Give a ticket reference; a cancellation needs the supplier's reference, and accepting needs both confirmations."),
            };
    }

    /// <summary>
    /// ADR 0040: cancels at the supplier a flight found booked after it was concluded not booked. 202 while the
    /// cancellation is pending (the Worker looks it up by our reference), 200 once it is settled (Cancelled, or back in
    /// review after a refusal). A repeat finds it no longer in review: 409 with where it stands.
    /// </summary>
    public static async Task<Results<Ok<LateBookingCancellationResponse>, Accepted<LateBookingCancellationResponse>, ProblemHttpResult>> CancelLateBooking(
        Guid orderId, Guid itemId, LateBookingCancellationRequest request, ClaimsPrincipal user, HttpContext http,
        ResolveBookingReviewHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.CancelLateBookingAtSupplierAsync(
            new CancelLateBookingAtSupplier(orderId, itemId, user.StaffId()!, request.Reason!, AuditSources.From(http)), cancellationToken);
        if (result.IsSuccess && result.Value.AlreadySettled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: "not-booked-after-release",
                title: "This item is not a flight booked after release awaiting a decision.",
                extensions: new Dictionary<string, object?> { ["itemStatus"] = result.Value.Status.ToString() });
        }

        if (result.IsSuccess)
        {
            var response = new LateBookingCancellationResponse(result.Value.OrderId, result.Value.ItemId, result.Value.Status.ToString());
            return result.Value.Status is OrderItemStatus.CancellationPending ? TypedResults.Accepted((string?)null, response) : TypedResults.Ok(response);
        }

        return result.Error switch
        {
            BookingReviewFailure.NotFound => Problem(StatusCodes.Status404NotFound, "order-item-not-found", "This order item was not found."),
            BookingReviewFailure.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "The order changed at the same time. Check again."),
            _ => Problem(StatusCodes.Status400BadRequest, "invalid-request", "Give a ticket reference (3 to 200 letters, digits, spaces or . _ : / # -)."),
        };
    }

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

internal sealed record AdminOrderPage(IReadOnlyList<AdminOrderSummary> Orders, string? NextCursor);

/// <param name="SurnameMatchesCapped">
/// A surname search stopped after checking its most orders per request before filling the page: <paramref name="NextCursor"/>
/// continues it, and a date, a status or another term narrows it (they apply before the surname).
/// </param>
internal sealed record AdminOrderSearchPage(IReadOnlyList<AdminOrderSummary> Orders, string? NextCursor, bool SurnameMatchesCapped);

/// <summary>BO-1: distinct orders per operations queue. A count is null when the caller may not list that queue.</summary>
internal sealed record OperationsQueueCounts(
    int ManualReview, int PendingConfirmation, int Booking, int CancellationPending, int BookedAfterRelease,
    int? OpenCancellationRequests, int? RefundsAwaitingApproval, int? OutboxDeadLetters);

/// <param name="CustomerId">Our internal customer id (opaque); never the customer's personal data.</param>
/// <param name="PaymentSettlementRequestedAt">When the payment's charge or release was requested (once per order); null while unsettled.</param>
internal sealed record AdminOrderSummary(
    Guid OrderId, string Status, DateTimeOffset CreatedAt, string CustomerId, string? PaymentId, IReadOnlyList<AdminOrderItem> Items,
    DateTimeOffset? PaymentSettlementRequestedAt = null)
{
    public static AdminOrderSummary From(Order order) => new(
        order.Id, order.Status.ToString(), order.CreatedAt, order.CustomerId, order.PaymentAuthorizationId, [.. order.Items.Select(AdminOrderItem.From)],
        order.PaymentSettlementRequestedAt);
}

/// <param name="Product">Flight or Hotel.</param>
/// <param name="TicketNumbers">A flight's issued ticket numbers (ADR 0036); empty until ticketed, and for a hotel.</param>
/// <param name="TicketingDeadline">When the supplier lets a flight's unticketed booking lapse, when known.</param>
/// <param name="SupplierCancellationRefused">The supplier refused to cancel this flight (ADR 0037): only then may staff record a desk cancellation.</param>
/// <param name="CancellationKind">How the supplier cancelled it: BookingCancelled, TicketsVoided or TicketsRefunded.</param>
/// <param name="BookedAfterReleaseAt">ADR 0040: when the supplier was found to hold a booking for this item after it was concluded not booked; null otherwise.</param>
internal sealed record AdminOrderItem(
    Guid ItemId, Guid SelectedOfferId, string Status, OrderAmountResponse AgreedPrice, string? ProviderId, string? BookingReference, string? Ticketing, DateTimeOffset? BookingStartedAt,
    string Product = "Flight", IReadOnlyList<string>? TicketNumbers = null, DateTimeOffset? TicketingDeadline = null,
    bool SupplierCancellationRefused = false, string? CancellationKind = null, AdminItemPriceResponse? Price = null, DateTimeOffset? BookedAfterReleaseAt = null)
{
    public static AdminOrderItem From(OrderItem item) => new(
        item.Id,
        item.SelectedOfferId,
        item.Status.ToString(),
        new OrderAmountResponse(item.AgreedPrice.Amount.ToString(CultureInfo.InvariantCulture), item.AgreedPrice.Currency.Value),
        item.ProviderId,
        item.SupplierLocator,
        item.Ticketing?.ToString(),
        item.BookingStartedAt,
        item.Product.ToString(),
        item.TicketNumbers is { } numbers ? numbers.Split(',') : [],
        item.TicketingDeadline,
        item.SupplierRefusedCancellation,
        item.SupplierCancellationKind,
        AdminItemPriceResponse.From(item.Price, item.PromoCode),
        item.BookedAfterReleaseAt);
}

/// <summary>
/// The agreed price's make-up for operations (ADR 0038, staff only: the net price and the markup are Internal data): the
/// supplier's price, our markup and service fee, the customer's total, and the pricing rule that set the charges.
/// </summary>
internal sealed record AdminItemPriceResponse(
    OrderAmountResponse SupplierPrice, OrderAmountResponse Markup, OrderAmountResponse ServiceFee, OrderAmountResponse Total, Guid? PricingRuleId, int? PricingRuleVersion,
    OrderAmountResponse? Discount = null, string? PromoCode = null)
{
    public static AdminItemPriceResponse From(ItemPrice price, string? promoCode) => new(
        Amount(price.Supplier), Amount(price.Markup), Amount(price.ServiceFee), Amount(price.Total), price.RuleId, price.RuleVersion,
        price.Discount.Amount > 0 ? Amount(price.Discount) : null, promoCode);

    // At the stored scale (decimal(19,4)): the same text when first answered as when read back later (a replay), even for a
    // charge that was computed as a plain 0.
    private static OrderAmountResponse Amount(Money money) => new((money.Amount + 0.0000m).ToString(CultureInfo.InvariantCulture), money.Currency.Value);
}

/// <summary>
/// A hotel item's stay for operations (ADR 0030): the property, dates, room and board from Hotels, and the cancellation
/// terms the customer agreed to (the order's snapshot, which a cancellation refund follows). Never guest data.
/// </summary>
/// <param name="TimeZone">The property's IANA time zone (the deadline is an instant; show it in this zone).</param>
internal sealed record AdminHotelStay(
    Guid ItemId, string Hotel, string Address, string CityCode, string CountryCode, DateOnly CheckIn, DateOnly CheckOut, int Nights, string Room,
    string Board, string TimeZone, bool Booked, CancellationTermsResponse? AgreedCancellation)
{
    public static AdminHotelStay From(OrderItem item, HotelStay stay) => new(
        item.Id, stay.PropertyName, stay.AddressLine, stay.CityCode, stay.CountryCode, stay.CheckIn, stay.CheckOut, stay.Nights, stay.Room, stay.Board,
        stay.TimeZone, stay.Booked,
        item.CancellationTerms is { } terms
            ? new CancellationTermsResponse(
                terms.Refundable,
                terms.FreeUntil,
                terms.PenaltyAmount is { } penalty
                    ? new OrderAmountResponse(penalty.ToString(CultureInfo.InvariantCulture), item.AgreedPrice.Currency.Value)
                    : null)
            : null);
}

/// <param name="CancellationRequest">The customer's latest cancellation request (ADR 0029), if any.</param>
/// <param name="Stays">Each hotel item's stay (ADR 0030); empty for flights.</param>
internal sealed record AdminOrderDetail(
    AdminOrderSummary Order, IReadOnlyList<AdminTimelineEntry> Timeline, AdminCancellationRequest? CancellationRequest, IReadOnlyList<AdminHotelStay> Stays)
{
    public static AdminOrderDetail From(
        Order order, CancellationRequest? cancellation = null, IReadOnlyList<AdminHotelStay>? stays = null, IReadOnlyDictionary<string, string>? staffNames = null) => new(
        AdminOrderSummary.From(order),
        [.. order.Timeline.OrderBy(e => e.At).ThenBy(e => e.Id).Select(e => new AdminTimelineEntry(
            e.At, e.Actor, e.ItemId, e.FromStatus, e.ToStatus, e.Reason, e.CorrelationId, e.ProviderReference, NameOf(e.Actor, staffNames)))],
        cancellation is null ? null : AdminCancellationRequest.From(cancellation),
        stays ?? []);

    private static string? NameOf(string actor, IReadOnlyDictionary<string, string>? names) =>
        names is not null && actor.StartsWith(OperationsOrderDetailsQuery.StaffActorPrefix, StringComparison.Ordinal)
        && names.TryGetValue(actor[OperationsOrderDetailsQuery.StaffActorPrefix.Length..], out var name) ? name : null;
}

/// <param name="ActorName">BO-1: the staff member's display name, when the actor is staff and their name is known (PII, staff only).</param>
internal sealed record AdminTimelineEntry(
    DateTimeOffset At, string Actor, Guid? ItemId, string? FromStatus, string ToStatus, string Reason, string? CorrelationId, string? ProviderReference, string? ActorName = null);

/// <param name="Resolved">The check settled the booking (Confirmed or Failed); false when it stays in review.</param>
internal sealed record BookingReviewCheckResponse(Guid OrderId, Guid ItemId, string ItemStatus, bool Resolved);

/// <param name="Status">The item's status: CancellationPending while the supplier's answer is awaited; Cancelled, or ManualReview after a refusal.</param>
internal sealed record LateBookingCancellationResponse(Guid OrderId, Guid ItemId, string Status);
