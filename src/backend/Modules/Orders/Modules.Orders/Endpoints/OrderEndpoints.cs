using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Endpoints;

/// <summary>
/// Creates the signed-in customer's order for a flight or hotel selection that was revalidated (and, if its price
/// changed, accepted). Only the selection id is sent: the price comes from Flights or Hotels, never from the client.
/// Public because the .NET 10 validation source generator skips internal types (ADR 0003). The name keeps "Flight"
/// deliberately: it is the v1 contract's schema name, and renaming it would break generated clients within v1.
/// </summary>
public sealed class CreateFlightOrderRequest
{
    [Required]
    public Guid? SelectedOfferId { get; init; }

    /// <summary>What the selection is: "Flight" (the default) or "Hotel" (ADR 0030), selected through its own endpoints.</summary>
    [RegularExpression("^(Flight|Hotel)$")]
    public string? Product { get; init; }
}

/// <summary>
/// Pays for the order and books it (authorize → book → capture). The token is the payment provider's opaque token from
/// its hosted card fields (never card data, SAQ-A); the amount always comes from the order, never from the client.
/// </summary>
public sealed class CheckoutRequest
{
    [Required]
    [StringLength(255, MinimumLength = 1)]
    public string? PaymentMethodToken { get; init; }
}

/// <summary>The promo code to apply to the order (ADR 0054). Only the code: the server computes the discount.</summary>
public sealed class ApplyPromoCodeRequest
{
    [Required]
    [StringLength(40, MinimumLength = 1)]
    public string? Code { get; init; }
}

/// <summary>
/// The customer's orders (ADR 0005, 0008). Thin: the customer id comes from the validated token only, never from the
/// request, and every order is looked up by its owner, so another customer's order is simply not found (no IDOR).
/// </summary>
internal static class OrderEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    // 201 when this request created the order; 200 when the same key and selection were already ordered (a replay). A
    // replay returns the order as it is NOW (the same resource, perhaps later in its lifecycle), not a stored response.
    public static async Task<Results<Created<OrderResponse>, Ok<OrderResponse>, ProblemHttpResult>> Create(
        CreateFlightOrderRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user,
        HttpContext http,
        CreateOrderHandler handler,
        CancellationToken cancellationToken)
    {
        // The W3C trace id, so timeline entries line up with traces (observability.md).
        var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
        var product = request.Product is "Hotel" ? OrderProduct.Hotel : OrderProduct.Flight;
        var command = new CreateOrder(user.CustomerId()!, idempotencyKey ?? string.Empty, request.SelectedOfferId!.Value, correlationId, product);
        var result = await handler.HandleAsync(command, cancellationToken);
        if (result.IsSuccess)
        {
            var response = OrderResponse.From(result.Value.Order);
            return result.Value.Created ? TypedResults.Created($"/api/v1/orders/{response.OrderId}", response) : TypedResults.Ok(response);
        }

        return result.Error switch
        {
            CreateOrderFailure.InvalidIdempotencyKey => Problem(StatusCodes.Status400BadRequest, "idempotency-key-required",
                $"Send a unique {IdempotencyKeyHeader} header (1 to {CreateOrderHandler.MaxIdempotencyKeyLength} visible characters) and reuse it when retrying."),
            CreateOrderFailure.IdempotencyKeyReused => Problem(StatusCodes.Status409Conflict, "idempotency-conflict",
                "This idempotency key was already used for another selection."),
            CreateOrderFailure.SelectionAlreadyOrdered already => Problem(StatusCodes.Status409Conflict, "selection-already-ordered",
                "This selection already has an order.", new Dictionary<string, object?> { ["orderId"] = already.OrderId }),
            CreateOrderFailure.SelectionUnavailable unavailable => Unavailable(unavailable.Reason, product),
            CreateOrderFailure.CustomerRequired => Problem(StatusCodes.Status403Forbidden, "customer-required", "Sign in to create an order."),
            _ => throw new InvalidOperationException($"Unmapped order failure {result.Error.GetType().Name}."),
        };
    }

    // 200 with the outcome (booked, declined, a challenge to complete, or not booked and released); 202 while the booking
    // or payment outcome is still being settled (poll the order). The same key repeats the same attempt; a new key after
    // a decline starts another. Never a reason for a decline, never a manual review (generic declines).
    public static async Task<Results<Ok<CheckoutResponse>, Accepted<CheckoutResponse>, ProblemHttpResult>> Checkout(
        Guid orderId,
        CheckoutRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user,
        HttpContext http,
        AuthorizeCheckoutHandler handler,
        IOrderStore store,
        CancellationToken cancellationToken)
    {
        // The same rule as order creation: stored as varchar, so only visible ASCII, never two keys that collapse into one.
        if (!CreateOrderHandler.IsValidKey(idempotencyKey))
        {
            return Problem(StatusCodes.Status400BadRequest, "idempotency-key-required",
                $"Send a unique {IdempotencyKeyHeader} header (1 to {CreateOrderHandler.MaxIdempotencyKeyLength} visible characters) and reuse it when retrying.");
        }

        var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
        var result = await handler.HandleAsync(
            new AuthorizeCheckout(orderId, user.CustomerId()!, idempotencyKey!, request.PaymentMethodToken!, correlationId), cancellationToken);
        if (!result.IsSuccess)
        {
            return CheckoutProblem(result.Error);
        }

        var order = await store.FindOwnedAsync(orderId, user.CustomerId()!, cancellationToken);
        var response = CheckoutResponse.From(result.Value, order is null ? null : OrderResponse.From(order));
        return result.Value.Status is CheckoutStatus.BookingPending or CheckoutStatus.PaymentPending
            ? TypedResults.Accepted($"/api/v1/orders/{orderId}", response)
            : TypedResults.Ok(response);
    }

    public static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> ApplyPromoCode(
        Guid orderId, ApplyPromoCodeRequest request, ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        PromoAnswer(await handler.ApplyAsync(orderId, user.CustomerId()!, request.Code!, CorrelationId(http), cancellationToken));

    public static async Task<Results<Ok<PromoOffersResponse>, ProblemHttpResult>> ListPromoOffers(
        Guid orderId, ClaimsPrincipal user, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        await handler.ListOffersAsync(orderId, user.CustomerId()!, cancellationToken) is { } offers
            ? TypedResults.Ok(new PromoOffersResponse([.. offers.Select(o => new PromoOfferResponse(
                o.Code, new OrderAmountResponse(o.Discount.Amount.ToString(CultureInfo.InvariantCulture), o.Discount.Currency.Value),
                o.Percent?.ToString("0.##", CultureInfo.InvariantCulture), o.ValidUntil))]))
            : Problem(StatusCodes.Status404NotFound, "order-not-found", "This order was not found.");

    public static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> RemovePromoCode(
        Guid orderId, ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        PromoAnswer(await handler.RemoveAsync(orderId, user.CustomerId()!, CorrelationId(http), cancellationToken));

    private static Results<Ok<OrderResponse>, ProblemHttpResult> PromoAnswer(PromoCodeResult result) => result.Change switch
    {
        PromoCodeChange.Done => TypedResults.Ok(OrderResponse.From(result.Order!)),
        PromoCodeChange.NotFound => Problem(StatusCodes.Status404NotFound, "order-not-found", "This order was not found."),
        PromoCodeChange.NotAwaitingPayment => Problem(StatusCodes.Status409Conflict, "order-not-awaiting-payment", "This order's promo code cannot be changed now."),
        PromoCodeChange.PaymentStarted => Problem(StatusCodes.Status409Conflict, "payment-started", "Payment has started, so the promo code cannot be changed."),
        PromoCodeChange.Rejected => Problem(StatusCodes.Status422UnprocessableEntity, "promo-code-rejected", "This promo code cannot be used for this order.",
            new Dictionary<string, object?> { ["reason"] = result.Rejection.ToString() }),
        _ => Problem(StatusCodes.Status503ServiceUnavailable, "try-again", "We could not update your promo code right now. Please try again."),
    };

    private static string CorrelationId(HttpContext http) => System.Diagnostics.Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;

    public static async Task<Results<Ok<OrderResponse>, NotFound>> Get(
        Guid orderId, ClaimsPrincipal user, CustomerOrderDetailsQuery query, CancellationToken cancellationToken) =>
        await query.GetOwnedAsync(orderId, user.CustomerId()!, cancellationToken) is { } details
            ? TypedResults.Ok(OrderResponse.From(details.Order, details.Cancellation, details.Booked) with { Refunds = RefundSummaryResponse.For(details.Refunds) })
            : TypedResults.NotFound();

    // CUS-18: an indicative estimate before asking to cancel (staff still cancel, ADR 0029). A flight is a paid supplier read.
    public static async Task<Results<Ok<CancellationQuoteResponse>, ProblemHttpResult>> Quote(
        Guid orderId, ClaimsPrincipal user, CustomerCancellationQuoteQuery query, CancellationToken cancellationToken)
    {
        var (outcome, quote) = await query.QuoteOwnedAsync(orderId, user.CustomerId()!, cancellationToken);
        return outcome switch
        {
            CustomerQuoteOutcome.Quoted => TypedResults.Ok(CancellationQuoteResponse.From(quote!)),
            CustomerQuoteOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "order-not-found", "This order was not found."),
            CustomerQuoteOutcome.NotCancellable => Problem(StatusCodes.Status409Conflict, "not-cancellable", "This booking cannot be cancelled now."),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, "try-again", "We cannot estimate your refund right now. You can still ask to cancel."),
        };
    }

    private static ProblemHttpResult CheckoutProblem(CheckoutFailure failure) => failure switch
    {
        CheckoutFailure.NotFound => Problem(StatusCodes.Status404NotFound, "order-not-found", "This order was not found."),
        CheckoutFailure.InvalidRequest => Problem(StatusCodes.Status400BadRequest, "invalid-checkout", "This checkout request is not valid."),
        CheckoutFailure.NotAwaitingPayment => Problem(StatusCodes.Status409Conflict, "order-not-payable", "This order cannot be paid for now."),
        CheckoutFailure.IdempotencyKeyReused => Problem(StatusCodes.Status409Conflict, "idempotency-conflict", "This idempotency key was already used for another payment."),
        CheckoutFailure.PaymentInProgress => Problem(StatusCodes.Status409Conflict, "payment-in-progress", "Another payment for this order is still being processed."),
        CheckoutFailure.AuthorizedButNotBookable => Problem(StatusCodes.Status409Conflict, "order-not-bookable",
            "This booking cannot go ahead. You have not been charged, and the hold on your payment is released."),
        CheckoutFailure.PriceChanged => Problem(StatusCodes.Status422UnprocessableEntity, "price-changed",
            "The price changed. Confirm the new price before paying."),
        CheckoutFailure.PromoDiscountChanged => Problem(StatusCodes.Status422UnprocessableEntity, "promo-discount-changed",
            "The total with your promo code changed. Check the new total before paying. You have not been charged."),
        CheckoutFailure.OfferExpired => Problem(StatusCodes.Status422UnprocessableEntity, "offer-expired", "This offer is no longer available. Please search again."),
        CheckoutFailure.SoldOut => Problem(StatusCodes.Status422UnprocessableEntity, "sold-out", "This flight is no longer available. Please search again."),
        CheckoutFailure.CannotBeSold refused => CannotBeSold(refused.Reason),
        CheckoutFailure.SupplierCannotBook => Problem(StatusCodes.Status422UnprocessableEntity, "not-bookable", "This flight cannot be booked online yet. Please search again."),
        CheckoutFailure.InvalidPaymentMethod => Problem(StatusCodes.Status422UnprocessableEntity, "invalid-payment-method", "This payment method cannot be used."),
        CheckoutFailure.TravellersIncomplete incomplete => Problem(StatusCodes.Status422UnprocessableEntity, "travellers-incomplete",
            "Give every traveller's details and the contact first.", new Dictionary<string, object?> { ["documentsRequired"] = incomplete.DocumentsRequired }),
        // Q10: a generic message, never that a limit exists.
        CheckoutFailure.AttemptLimitReached => Problem(StatusCodes.Status422UnprocessableEntity, "payment-not-accepted",
            "We could not take this payment. Please try again later or contact support."),
        CheckoutFailure.PaymentNotAvailable => Problem(StatusCodes.Status422UnprocessableEntity, "payment-not-available",
            "We cannot take payment in this currency yet. You have not been charged."),
        _ => Problem(StatusCodes.Status503ServiceUnavailable, "try-again", "We could not complete this right now. You have not been charged. Please try again."),
    };

    // What the customer can do next, per failure-scenarios.md (F-01..F-03); supplier details are never passed on.
    private static ProblemHttpResult Unavailable(ItemUnavailable reason, OrderProduct product) => reason switch
    {
        ItemUnavailable.NeedsPriceCheck => Problem(StatusCodes.Status409Conflict, "price-check-required",
            product is OrderProduct.Hotel
                ? "Confirm the price with the hotel (and accept any change) before ordering."
                : "Confirm the price with the airline (and accept any change) before ordering."),
        ItemUnavailable.Expired or ItemUnavailable.NotFound => Problem(StatusCodes.Status422UnprocessableEntity, "offer-expired",
            "This offer is no longer available. Please search again."),
        ItemUnavailable.SoldOut => Problem(StatusCodes.Status422UnprocessableEntity, "sold-out",
            product is OrderProduct.Hotel ? "This room is no longer available. Please search again." : "This flight is no longer available. Please search again."),
        ItemUnavailable.DepartsTooSoon or ItemUnavailable.ReturnTooSoon => CannotBeSold(reason),
        ItemUnavailable.SupplierCannotBook => Problem(StatusCodes.Status422UnprocessableEntity, "not-bookable",
            product is OrderProduct.Hotel ? "This stay cannot be booked online yet. Please search again." : "This flight cannot be booked online yet. Please search again."),
        _ => Problem(StatusCodes.Status503ServiceUnavailable, "try-again",
            product is OrderProduct.Hotel ? "We could not check this stay right now. Please try again." : "We could not check this flight right now. Please try again."),
    };

    // F-160 and F-161, as Flights says them at search and selection.
    private static ProblemHttpResult CannotBeSold(ItemUnavailable reason) => reason is ItemUnavailable.ReturnTooSoon
        ? Problem(StatusCodes.Status422UnprocessableEntity, "return-too-soon",
            "The return leaves too soon after the outbound flight lands. Please search again with a later return.")
        : Problem(StatusCodes.Status422UnprocessableEntity, "departure-too-soon",
            "This flight leaves too soon to be booked. Please search again for a later flight.");

    private static ProblemHttpResult Problem(int status, string type, string title, IDictionary<string, object?>? extensions = null) =>
        TypedResults.Problem(statusCode: status, type: type, title: title, extensions: extensions);
}

/// <summary>The customer's order. Never the customer id, the idempotency key or supplier references.</summary>
/// <param name="CancellationRequest">The customer's latest cancellation request (ADR 0029), on the order's own page; null in lists.</param>
internal sealed record OrderResponse(
    Guid OrderId, string Status, DateTimeOffset CreatedAt, IReadOnlyList<OrderItemResponse> Items, CancellationRequestResponse? CancellationRequest)
{
    /// <summary>The order's refunds as the customer may see them (CUS-19), on the order's own page; null in lists.</summary>
    public IReadOnlyList<RefundSummaryResponse>? Refunds { get; init; }

    /// <summary>The promo code applied to the order (ADR 0054), if any; its discount is in the item's price breakdown.</summary>
    public string? PromoCode { get; init; }

    // The customer's vocabulary is unchanged by ticketing (ADR 0036): a flight is confirmed to them once ticketed, still
    // pending while its tickets are awaited, and failed when they were not issued (it is not charged).
    internal static string CustomerStatus(OrderItem item) => item switch
    {
        // A failed flight whose booking is still being cancelled at the supplier: its hold is not released yet.
        { AwaitsTickets: true } or { Status: OrderItemStatus.Ticketing } or { AwaitsSupplierCancel: true } => nameof(OrderItemStatus.PendingConfirmation),
        { Status: OrderItemStatus.Fulfilled } => nameof(OrderItemStatus.Confirmed),
        { Status: OrderItemStatus.FulfilmentFailed } => nameof(OrderItemStatus.Failed),
        // ADR 0037: the booking stands until the supplier cancels it, so the customer sees what it was.
        { Status: OrderItemStatus.CancellationPending } => item.NeverTicketed ? nameof(OrderItemStatus.PendingConfirmation) : nameof(OrderItemStatus.Confirmed),
        _ => item.Status.ToString(),
    };

    // ADR 0040: a booking found after the item was concluded not booked is not the customer's booking unless a person
    // accepted it (while the hold was held): not booked once it can no longer be charged, in review until decided.
    internal static string CustomerStatus(Order order, OrderItem item) =>
        order.IsUnchargedLateBooking(item) ? nameof(OrderItemStatus.Failed)
        : item is { BookedAfterReleaseAt: not null, Status: OrderItemStatus.ManualReview or OrderItemStatus.CancellationPending } ? nameof(OrderItemStatus.ManualReview)
        : CustomerStatus(item);

    public static OrderResponse From(Order order, CancellationRequest? cancellation = null, IReadOnlyDictionary<Guid, BookedItemDetails>? booked = null) => new(
        order.Id,
        order.Status.ToString(),
        order.CreatedAt,
        order.Items.Select(item => new OrderItemResponse(
            item.Id,
            item.Product.ToString(),
            item.SelectedOfferId,
            CustomerStatus(order, item),
            new OrderAmountResponse(item.AgreedPrice.Amount.ToString(CultureInfo.InvariantCulture), item.AgreedPrice.Currency.Value),
            item.OfferExpiresAt,
            item.AcceptedPriceQuoteId is not null,
            item.BookedAfterReleaseAt is null ? item.SupplierLocator : null,
            item.Ticketing?.ToString(),
            item.TravellerNeeds is { IsKnown: true } needs
                ? new TravellersNeededResponse(needs.Adults, needs.Children, needs.Infants, needs.DocumentsRequired,
                    needs.LastTravelDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : null,
            item.CancellationTerms is { } terms
                ? new CancellationTermsResponse(
                    terms.Refundable,
                    terms.FreeUntil,
                    terms.PenaltyAmount is { } penalty
                        ? new OrderAmountResponse(penalty.ToString(CultureInfo.InvariantCulture), item.AgreedPrice.Currency.Value)
                        : null)
                : null,
            booked?.GetValueOrDefault(item.Id)?.Flight is { } flight ? FlightItineraryResponse.From(flight) : null,
            booked?.GetValueOrDefault(item.Id)?.Hotel is { } stay ? HotelStayResponse.From(stay) : null)
        {
            PriceBreakdown = OrderPriceBreakdownResponse.From(item.Price),
            TicketNumbers = item.BookedAfterReleaseAt is null ? item.IssuedTicketNumbers : [],
        }).ToList(),
        cancellation is null ? null : CancellationRequestResponse.From(cancellation))
    {
        PromoCode = order.Items.Select(i => i.PromoCode).FirstOrDefault(c => c is not null),
    };
}

/// <summary>The coupons the customer could apply to this order, the largest discount first.</summary>
internal sealed record PromoOffersResponse(IReadOnlyList<PromoOfferResponse> Offers);

/// <param name="Discount">What the code takes off this order's total now.</param>
/// <param name="Percent">For a percent discount, for example "10"; null for a fixed amount.</param>
internal sealed record PromoOfferResponse(string Code, OrderAmountResponse Discount, string? Percent, DateTimeOffset ValidUntil);

/// <param name="PriceChangeAccepted">The customer accepted a changed price for this item before ordering (F-01).</param>
/// <param name="Travellers">The travellers to give before payment (Q9); null for an order made before this was recorded.</param>
/// <param name="Product">Flight or Hotel.</param>
/// <param name="BookingReference">The supplier's booking reference (a PNR, or a hotel confirmation number), once confirmed.</param>
/// <param name="Ticketing">Pending or Issued, once a flight is confirmed; null for a hotel stay.</param>
/// <param name="Cancellation">A hotel stay's agreed cancellation terms; null for a flight.</param>
internal sealed record OrderItemResponse(
    Guid ItemId, string Product, Guid SelectedOfferId, string Status, OrderAmountResponse AgreedPrice, DateTimeOffset OfferExpiresAt, bool PriceChangeAccepted,
    string? BookingReference, string? Ticketing, TravellersNeededResponse? Travellers, CancellationTermsResponse? Cancellation = null,
    FlightItineraryResponse? Flight = null, HotelStayResponse? Hotel = null)
{
    /// <summary>The agreed price as the customer sees it (ADR 0038): the fare and our service fee, which add up to the total.</summary>
    public required OrderPriceBreakdownResponse PriceBreakdown { get; init; }

    /// <summary>A ticketed flight's e-ticket numbers (CUS-16); empty until ticketed, once cancelled or failed, and for a hotel.</summary>
    public IReadOnlyList<string> TicketNumbers { get; init; } = [];
}

/// <summary>
/// One refund of the customer's order (CUS-19, F-68), in the customer's words: Processing, Refunded, Delayed (a person
/// follows it up) or NoRefund. The amount only once approved (ADR 0027: nothing is promised before), at the stored scale.
/// Never the staff reason, who opened or decided it, our fee or the supplier's refund; a rejected case is not shown, nor a
/// failed refund once it is paid again under a later case (F-43).
/// </summary>
/// <param name="ItemIds">The cancelled items; empty for a goodwill refund.</param>
internal sealed record RefundSummaryResponse(
    Guid RefundId, string Status, OrderAmountResponse? Amount, DateTimeOffset OpenedAt, DateTimeOffset? RefundedAt, IReadOnlyList<Guid> ItemIds)
{
    public static IReadOnlyList<RefundSummaryResponse> For(IReadOnlyList<RefundCase> cases) =>
        [.. cases.Where(c => c.Status is not RefundCaseStatus.Rejected && !Replaced(c, cases)).OrderBy(c => c.RequestedAt).Select(From)];

    // F-43: a failed refund paid again under a later case (a goodwill one, as its items are already cancelled, or one for
    // the same items) of the same amount is not shown as still delayed next to it.
    private static bool Replaced(RefundCase failed, IReadOnlyList<RefundCase> cases) =>
        failed.Status is RefundCaseStatus.RefundFailed
        && cases.Any(c => c.RequestedAt > failed.RequestedAt && c.Status is RefundCaseStatus.Approved or RefundCaseStatus.Refunded
            && c.CurrencyCode == failed.CurrencyCode && c.AmountValue == failed.AmountValue
            && (c.CancelledItemIds.Count == 0 || c.CancelledItemIds.Order().SequenceEqual(failed.CancelledItemIds.Order())));

    private static RefundSummaryResponse From(RefundCase c)
    {
        var status = c.Status switch
        {
            RefundCaseStatus.Refunded => "Refunded",
            RefundCaseStatus.RefundFailed => "Delayed",
            RefundCaseStatus.NoRefund => "NoRefund",
            _ => "Processing", // AwaitingSupplier, PendingApproval, Approved
        };
        var amount = c.Status is RefundCaseStatus.Approved or RefundCaseStatus.Refunded or RefundCaseStatus.RefundFailed
            ? new OrderAmountResponse((c.AmountValue + 0.0000m).ToString(CultureInfo.InvariantCulture), c.CurrencyCode)
            : c.Status is RefundCaseStatus.NoRefund ? new OrderAmountResponse(0.0000m.ToString(CultureInfo.InvariantCulture), c.CurrencyCode) : null;
        return new RefundSummaryResponse(c.Id, status, amount, c.RequestedAt, c.Status is RefundCaseStatus.Refunded ? c.SettledAt : null, c.CancelledItemIds);
    }
}

/// <summary>
/// The customer's indicative cancellation quote (CUS-18): as of <paramref name="QuotedAt"/>, never stored or charged by;
/// staff confirm the refund when the booking is cancelled. Never the supplier's refund to us or staff notes (F-68).
/// </summary>
/// <param name="TotalRefund">Only when every item's refund is known, in one currency.</param>
internal sealed record CancellationQuoteResponse(Guid OrderId, DateTimeOffset QuotedAt, IReadOnlyList<CancellationQuoteItemResponse> Items, OrderAmountResponse? TotalRefund)
{
    public static CancellationQuoteResponse From(CustomerQuote quote) => new(
        quote.OrderId,
        quote.QuotedAt,
        [.. quote.Items.Select(i => new CancellationQuoteItemResponse(i.ItemId, i.Product, i.Basis.ToString(), Amount(i.Paid),
            i.Refund is { } refund ? Amount(refund) : null, i.Fee is { } fee ? Amount(fee) : null, i.AtLeast))],
        quote.TotalRefund is { } total ? Amount(total) : null);

    private static OrderAmountResponse Amount(Money money) => new((money.Amount + 0.0000m).ToString(CultureInfo.InvariantCulture), money.Currency.Value);
}

/// <param name="Basis">NothingCharged, HotelTerms, SupplierQuote, KnownAfterCancellation or Unavailable.</param>
/// <param name="Refund">What the customer would get back; null when it is known only once cancelled, or cannot be estimated now.</param>
/// <param name="Fee">Our cancellation fee, when one applies.</param>
/// <param name="AtLeast">The refund is a minimum (a hotel's agreed terms).</param>
internal sealed record CancellationQuoteItemResponse(
    Guid ItemId, string Product, string Basis, OrderAmountResponse Paid, OrderAmountResponse? Refund, OrderAmountResponse? Fee, bool AtLeast);

/// <summary>
/// An item's agreed price for the customer (ADR 0038): the fare (with our markup folded in, never shown on its own), our
/// service fee, less a promo code's discount (ADR 0054; null without one), and the total they add up to. Never the
/// supplier's net price.
/// </summary>
internal sealed record OrderPriceBreakdownResponse(OrderAmountResponse Fare, OrderAmountResponse ServiceFee, OrderAmountResponse Total, OrderAmountResponse? Discount = null)
{
    public static OrderPriceBreakdownResponse From(ItemPrice price) => new(
        Amount(price.Fare), Amount(price.ServiceFee), Amount(price.Total), price.Discount.Amount > 0 ? Amount(price.Discount) : null);

    // At the stored scale (decimal(19,4)): the same text when first answered as when read back later (a replay), even for a
    // charge that was computed as a plain 0.
    private static OrderAmountResponse Amount(Money money) => new((money.Amount + 0.0000m).ToString(CultureInfo.InvariantCulture), money.Currency.Value);
}

/// <summary>The flights of a flight item (local times at each airport) and its passenger mix. On the order page and in My trips.</summary>
internal sealed record FlightItineraryResponse(IReadOnlyList<FlightLegResponse> Legs, string Cabin, int Adults, int Children, int Infants)
{
    public static FlightItineraryResponse From(FlightItinerary itinerary) => new(
        [.. itinerary.Legs.Select(leg => new FlightLegResponse([.. leg.Segments.Select(s => new FlightLegSegmentResponse(
            s.MarketingCarrier, s.FlightNumber, s.Origin, s.Destination, s.DepartureLocal, s.ArrivalLocal,
            s.OriginTimeZone, s.DestinationTimeZone, s.MarketingCarrierName))]))],
        itinerary.Cabin, itinerary.Adults, itinerary.Children, itinerary.Infants)
    {
        Fare = itinerary.Fare is { } fare ? FareTermsResponse.From(fare) : null,
    };

    /// <summary>What the booked fare includes and what cancelling or changing it costs (ADR 0056); null when it is not known.</summary>
    public FareTermsResponse? Fare { get; init; }
}

/// <summary>The fare as the supplier stated it, in search's vocabulary: "NotStated" and null mean it did not say.</summary>
internal sealed record FareTermsResponse(
    string? Family, FareTermsBaggageResponse? Baggage, string SeatSelection, string Meal, string Refund, string Change, IReadOnlyList<FareTermsPenaltyResponse> Penalties)
{
    public static FareTermsResponse From(FlightFareTerms fare) => new(
        fare.Family,
        fare is { CheckedBags: { } checkedBags, CabinBags: { } cabinBags }
            ? new FareTermsBaggageResponse(checkedBags, cabinBags, fare.CheckedBagMaxWeightKg, fare.CabinBagMaxWeightKg)
            : null,
        fare.SeatSelection, fare.Meal, fare.Refund, fare.Change,
        [.. fare.Penalties.Select(p => new FareTermsPenaltyResponse(
            p.Kind, p.Allowance, p.Fee is { } fee ? new OrderAmountResponse(fee.Amount.ToString(CultureInfo.InvariantCulture), fee.Currency.Value) : null,
            p.UntilHoursBeforeDeparture, p.UntilLocal))]);
}

/// <summary>Per traveller; weights per bag, when stated.</summary>
internal sealed record FareTermsBaggageResponse(int CheckedBags, int CabinBags, int? CheckedBagMaxWeightKg, int? CabinBagMaxWeightKg);

/// <param name="Kind">Cancellation or Change.</param>
/// <param name="Fee">What the airline keeps, for all travellers together; null when nothing is charged or it is not stated.</param>
/// <param name="UntilLocal">When the period ends, local time at the departure airport; null for the last one, or without a known time zone.</param>
internal sealed record FareTermsPenaltyResponse(string Kind, string Allowance, OrderAmountResponse? Fee, int? UntilHoursBeforeDeparture, DateTime? UntilLocal);

internal sealed record FlightLegResponse(IReadOnlyList<FlightLegSegmentResponse> Segments);

/// <summary>
/// One booked flight, as in search: departure and arrival are local times at the origin and destination airports (ADR 0010),
/// with those airports' IANA time zones when they are in the reference data (null otherwise), and the marketing airline's
/// name when it is in the reference data (null otherwise: show the code).
/// </summary>
internal sealed record FlightLegSegmentResponse(
    string MarketingCarrier, string FlightNumber, string Origin, string Destination, DateTime DepartureLocal, DateTime ArrivalLocal,
    string? OriginTimeZone, string? DestinationTimeZone, string? MarketingCarrierName);

/// <summary>The stay of a hotel item: the property, its local dates, the room and board. On the order page and in My trips.</summary>
/// <param name="TimeZone">The property's IANA time zone: its cancellation deadline is shown in it.</param>
internal sealed record HotelStayResponse(string Hotel, string Address, string CheckIn, string CheckOut, int Nights, string Room, string Board, string TimeZone)
{
    public static HotelStayResponse From(HotelStay stay) => new(
        stay.PropertyName, stay.AddressLine, stay.CheckIn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        stay.CheckOut.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), stay.Nights, stay.Room, stay.Board, stay.TimeZone);
}

/// <summary>
/// A hotel rate's cancellation terms as agreed (ADR 0030 §7): the refund on cancellation follows them. Null for a flight.
/// After <paramref name="FreeCancellationUntil"/>, <paramref name="PenaltyAfterDeadline"/> is kept (the whole price when null).
/// </summary>
internal sealed record CancellationTermsResponse(bool Refundable, DateTimeOffset? FreeCancellationUntil, OrderAmountResponse? PenaltyAfterDeadline);

/// <param name="Outcome">Booked, BookingPending, BookingFailed, ActionRequired, Declined, PaymentPending, PaymentFailed or PaymentUnavailable.</param>
/// <param name="Payment">What the customer may be told about the payment: Accepted, Released, ActionRequired, Declined, Pending or Unavailable.</param>
/// <param name="CustomerAction">For a challenge only: what the provider's browser library needs to complete it. Never logged.</param>
internal sealed record CheckoutResponse(Guid OrderId, string Outcome, string Payment, string? CustomerAction, OrderResponse? Order)
{
    public static CheckoutResponse From(CheckoutResult result, OrderResponse? order) => new(
        result.OrderId,
        // A manual review is never named to the customer (generic declines): payment Unavailable, "contact support".
        result.Status is CheckoutStatus.PaymentManualReview ? "PaymentUnavailable" : result.Status.ToString(),
        result.CustomerState.ToString(),
        result.CustomerAction,
        order);

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"OrderId = {OrderId}, Outcome = {Outcome}, Payment = {Payment}, CustomerAction = {(CustomerAction is null ? "null" : "[redacted]")}");
        return true;
    }
}

/// <param name="DocumentsRequired">The supplier requires a travel document for each traveller (Q9: collected only then).</param>
/// <param name="AgeOn">This item's last travel date (yyyy-MM-dd). The order's travellers are checked on the latest of its items' (infants under 2, children 2 to 11, adults 12 and over).</param>
internal sealed record TravellersNeededResponse(int Adults, int Children, int Infants, bool DocumentsRequired, string? AgeOn = null);

/// <summary>An amount as a decimal string with its ISO-4217 currency (api-design rules: never a JSON number).</summary>
internal sealed record OrderAmountResponse(string Amount, string Currency);
