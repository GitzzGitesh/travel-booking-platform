using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Endpoints;
using TravelBooking.Modules.Payments.Contracts;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// The customer's indicative cancellation quote (CUS-18; F-68, F-60): their own order only, through the staff quote's
/// formula, reduced to what the customer may see; never the supplier's refund to us, the staff basis or the supplier's kind.
/// </summary>
public sealed class CustomerCancellationQuoteTests
{
    private static readonly Guid _paymentId = Guid.NewGuid();
    private static readonly CurrencyCode _xts = OrderTests.Price.Currency;
    private readonly FakeTimeProvider _clock = new(OrderTests.Now.AddMinutes(1));
    private readonly StubBookings _flights = new();
    private readonly FakeStore _store = new();
    private readonly FakeRefundCaseStore _cases = new();
    private readonly FakePayments _payments = new();
    private readonly RefundOptions _refunds = new();
    private readonly Order _order = OrderTests.NewOrder();

    public CustomerCancellationQuoteTests() => _store.Orders.Add(_order);

    private Guid ItemId => _order.Items[0].Id;

    [Fact]
    public async Task Foreign_order_is_not_found()
    {
        Charged();

        (await Quote("cust-2")).Outcome.ShouldBe(CustomerQuoteOutcome.NotFound);
        _flights.Quoted.ShouldBeEmpty(); // no supplier is asked for someone else's order
    }

    [Fact]
    public async Task No_cancellable_item_is_not_cancellable()
    {
        (await Quote()).Outcome.ShouldBe(CustomerQuoteOutcome.NotCancellable); // still awaiting payment
    }

    [Fact]
    public async Task F68_supplier_refund_and_staff_basis_are_not_exposed()
    {
        Charged(fee: 10m);
        _flights.NextQuote = new FlightCancellationQuoteResult(FlightCancellationQuoteOutcome.Quoted, "TicketsRefunded", new Money(216m, _xts));

        var (outcome, quote) = await Quote();

        outcome.ShouldBe(CustomerQuoteOutcome.Quoted);
        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.Refund, item.Fee, item.Paid).ShouldBe((CustomerQuoteBasis.SupplierQuote, (Money?)new Money(206m, _xts), (Money?)new Money(10m, _xts), OrderTests.Price));
        var json = JsonSerializer.Serialize(CancellationQuoteResponse.From(quote), JsonSerializerOptions.Web);
        json.ShouldNotContain("supplierRefund", Case.Insensitive);
        json.ShouldNotContain("TicketsRefunded"); // the supplier's kind
        json.ShouldNotContain("less our fee"); // the staff basis text
        json.ShouldNotContain("neverCharged");
        json.ShouldContain("\"basis\":\"SupplierQuote\"");
    }

    [Fact]
    public async Task Unavailable_supplier_quote_maps_to_unavailable()
    {
        Charged();
        _flights.NextQuote = new FlightCancellationQuoteResult(FlightCancellationQuoteOutcome.Unavailable);

        (await Quote()).Outcome.ShouldBe(CustomerQuoteOutcome.Unavailable);
    }

    [Fact]
    public async Task A_charge_still_being_taken_is_known_after_cancellation_not_unavailable()
    {
        // Between booking and ticket issue the payment is held, not captured (ADR 0036): an ordinary state, not an outage.
        Charged();
        _payments.Balance = null;
        _payments.Live = new LiveOrderPayment(_paymentId, OrderPaymentStatus.Authorized, false);

        var (outcome, quote) = await Quote();

        outcome.ShouldBe(CustomerQuoteOutcome.Quoted);
        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.Refund).ShouldBe((CustomerQuoteBasis.KnownAfterCancellation, null));
        quote.TotalRefund.ShouldBeNull();
    }

    [Fact]
    public async Task Exceeds_refundable_maps_to_known_after_cancellation()
    {
        Charged(refunded: 100m); // other refunds hold part of it

        var (outcome, quote) = await Quote();

        outcome.ShouldBe(CustomerQuoteOutcome.Quoted);
        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.Refund, item.Paid).ShouldBe((CustomerQuoteBasis.KnownAfterCancellation, null, OrderTests.Price));
        quote.TotalRefund.ShouldBeNull();
    }

    [Fact]
    public async Task Total_only_when_every_item_is_known_in_one_currency()
    {
        Charged();
        _flights.NextQuote = new FlightCancellationQuoteResult(FlightCancellationQuoteOutcome.Quoted, "TicketsVoided", new Money(270m, _xts));
        (await Quote()).Quote!.TotalRefund.ShouldBe(new Money(270m, _xts));

        _flights.NextQuote = new FlightCancellationQuoteResult(FlightCancellationQuoteOutcome.NotQuotable);
        var (_, quote) = await Quote();
        (quote!.Items[0].Basis, quote.TotalRefund).ShouldBe((CustomerQuoteBasis.KnownAfterCancellation, null));
    }

    [Fact]
    public async Task Never_charged_is_nothing_charged()
    {
        _order.StartBooking(_paymentId.ToString(), Context());
        _order.Confirm(ItemId, "mock", "ABC234", Context(), TicketingStatus.Pending, _clock.GetUtcNow().AddHours(24)).IsSuccess.ShouldBeTrue();

        var (_, quote) = await Quote();

        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.Refund, item.Fee).ShouldBe((CustomerQuoteBasis.NothingCharged, (Money?)new Money(0m, _xts), null));
        _flights.Quoted.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_hotel_stay_is_quoted_by_its_agreed_terms_as_a_minimum()
    {
        var hotel = ChargedHotel(refunded: 0m);

        var (_, quote) = await Query().QuoteOwnedAsync(hotel.Id, "cust-1", CancellationToken.None);

        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.AtLeast, item.Refund).ShouldBe((CustomerQuoteBasis.HotelTerms, true, (Money?)OrderTests.Price)); // free cancellation still
    }

    [Fact]
    public async Task Hotel_terms_above_the_refundable_balance_map_to_known_after_cancellation()
    {
        var hotel = ChargedHotel(refunded: 100m); // a goodwill refund already made: the terms' full refund would be refused

        var (staffOutcome, _) = await new RefundQuoteQuery(_store, _cases, _payments, _flights, Options.Create(_refunds), _clock)
            .QuoteAsync(hotel.Id, hotel.Items[0].Id, CancellationToken.None);
        var (outcome, quote) = await Query().QuoteOwnedAsync(hotel.Id, "cust-1", CancellationToken.None);

        staffOutcome.ShouldBe(RefundQuoteOutcome.ExceedsRefundable); // as opening the case would refuse it
        outcome.ShouldBe(CustomerQuoteOutcome.Quoted);
        var item = quote!.Items.ShouldHaveSingleItem();
        (item.Basis, item.Refund).ShouldBe((CustomerQuoteBasis.KnownAfterCancellation, null));
        quote.TotalRefund.ShouldBeNull();
    }

    // A free-cancellation hotel stay, booked and charged: Payments holds the capture (less any refund already made).
    private Order ChargedHotel(decimal refunded)
    {
        var hotel = Order.CreateForHotel("cust-1", "key-h", Guid.NewGuid(), ItemPrice.WithoutCharges(OrderTests.Price), OrderTests.Now.AddMinutes(30), null,
            Context(), OrderTests.OneAdult, new CancellationTerms(true, OrderTests.Now.AddDays(10), 50m));
        hotel.StartBooking(_paymentId.ToString(), Context());
        hotel.Confirm(hotel.Items[0].Id, "mock-hotels", "MH1", Context(), ticketing: null).IsSuccess.ShouldBeTrue();
        hotel.SettlePayment(Context()).ShouldNotBeNull();
        _store.Orders.Add(hotel);
        _payments.Balance = new OrderPaymentBalance(_paymentId, OrderTests.Price, new Money(refunded, _xts));
        return hotel;
    }

    // Ticketed and charged: Payments holds the capture (less any refund already made).
    private void Charged(decimal refunded = 0m, decimal fee = 0m)
    {
        _refunds.CancellationFee[_xts.Value] = fee;
        _order.StartBooking(_paymentId.ToString(), Context());
        _order.Confirm(ItemId, "mock", "ABC234", Context(), TicketingStatus.Pending, _clock.GetUtcNow().AddHours(24)).IsSuccess.ShouldBeTrue();
        _order.StartTicketing(ItemId, Context());
        _order.Fulfil(ItemId, ["9990000000001"], Context()).IsSuccess.ShouldBeTrue();
        _order.SettlePayment(Context()).ShouldNotBeNull();
        _payments.Balance = new OrderPaymentBalance(_paymentId, OrderTests.Price, new Money(refunded, _xts));
    }

    private Task<(CustomerQuoteOutcome Outcome, CustomerQuote? Quote)> Quote(string customerId = "cust-1") =>
        Query().QuoteOwnedAsync(_order.Id, customerId, CancellationToken.None);

    private CustomerCancellationQuoteQuery Query() =>
        new(_store, new RefundQuoteQuery(_store, _cases, _payments, _flights, Options.Create(_refunds), _clock), _clock);

    private TransitionContext Context() => new(_clock.GetUtcNow(), "system", "trace-q");
}
