using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Payments.Contracts;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>Pricing's promo codes as a test sets them; unreadable (F-150) when <see cref="Next"/> is null.</summary>
internal sealed class StubPromoCodes : IPromoCodes
{
    public Result<PromoReservation, PromoRejection>? Next { get; set; }

    public List<PromoReservationRequest> Requests { get; } = [];

    public List<PromoOffersRequest> OfferRequests { get; } = [];

    public IReadOnlyList<PromoOffer> Offers { get; set; } = [];

    public Task<IReadOnlyList<PromoOffer>> ListOffersAsync(PromoOffersRequest request, CancellationToken cancellationToken)
    {
        OfferRequests.Add(request);
        return Task.FromResult(Offers);
    }

    public Task<Result<PromoReservation, PromoRejection>> ReserveAsync(PromoReservationRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Next is { } answer ? Task.FromResult(answer) : throw new PricingUnavailableException(new InvalidOperationException("The codes cannot be read."));
    }
}

/// <summary>The customer applies or removes a promo code on their own unpaid order (ADR 0054): F-146, F-150, F-153, F-154.</summary>
public sealed class PromoCodeHandlerTests
{
    private static readonly Guid _redemption = Guid.NewGuid();
    private readonly FakeStore _store = new();
    private readonly FakePayments _payments = new();
    private readonly StubPromoCodes _promoCodes = new() { Next = Accepted(27m) };
    private readonly Order _order = OrderTests.NewOrder(price: OrderTests.MarkedUp);

    public PromoCodeHandlerTests() => _store.Orders.Add(_order);

    private static Money M(decimal amount) => new(amount, OrderTests.Price.Currency);

    private static Result<PromoReservation, PromoRejection> Accepted(decimal discount) =>
        Result<PromoReservation, PromoRejection>.Success(new PromoReservation(_redemption, "SUMMER10", M(discount)));

    private PromoCodeHandler Handler() => new(_store, _promoCodes, _payments, new FakeTimeProvider(OrderTests.Now.AddMinutes(1)));

    private Task<PromoCodeResult> Apply(string customer = "cust-1") =>
        Handler().ApplyAsync(_order.Id, customer, "summer10", "trace-1", TestContext.Current.CancellationToken);

    private Task<PromoCodeResult> Remove(string customer = "cust-1") => Handler().RemoveAsync(_order.Id, customer, "trace-1", TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_discount_is_computed_on_the_server_side_price_before_any_discount()
    {
        var revision = _order.Revision;

        (await Apply()).Change.ShouldBe(PromoCodeChange.Done);
        (await Apply()).Change.ShouldBe(PromoCodeChange.Done);

        _promoCodes.Requests.Select(r => r.CustomerTotal).ShouldBe([M(270m), M(270m)]);
        _promoCodes.Requests[0].ShouldBe(new PromoReservationRequest(_order.Id, revision, "cust-1", "summer10", PricingProduct.Flight, M(270m)));
        (_order.Total, _order.Items[0].PromoCode).ShouldBe((M(243m), "SUMMER10"));
        _store.Published.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_coupon_list_is_for_the_customers_own_unpaid_order_on_the_total_before_any_discount()
    {
        _promoCodes.Offers = [new PromoOffer("SUMMER10", M(27m), 10m, OrderTests.Now.AddDays(1))];
        await Apply();

        (await Handler().ListOffersAsync(_order.Id, "cust-1", TestContext.Current.CancellationToken)).ShouldBe(_promoCodes.Offers);
        (await Handler().ListOffersAsync(_order.Id, "cust-2", TestContext.Current.CancellationToken)).ShouldBeNull();

        _promoCodes.OfferRequests.ShouldHaveSingleItem().ShouldBe(new PromoOffersRequest(_order.Id, "cust-1", PricingProduct.Flight, M(270m)));
    }

    [Fact]
    public async Task A_rejected_code_changes_nothing_and_keeps_the_one_applied()
    {
        await Apply();
        _promoCodes.Next = Result<PromoReservation, PromoRejection>.Failure(PromoRejection.Invalid);

        var refused = await Apply();

        (refused.Change, refused.Rejection).ShouldBe((PromoCodeChange.Rejected, PromoRejection.Invalid));
        _order.Total.ShouldBe(M(243m));
    }

    [Fact]
    public async Task F154_another_customers_order_is_not_found()
    {
        await Apply();

        (await Apply("cust-2")).Change.ShouldBe(PromoCodeChange.NotFound);
        (await Remove("cust-2")).Change.ShouldBe(PromoCodeChange.NotFound);

        _promoCodes.Requests.Count.ShouldBe(1);
        _order.Total.ShouldBe(M(243m));
    }

    [Fact]
    public async Task F153_once_a_payment_may_hold_funds_the_code_is_neither_applied_nor_removed()
    {
        await Apply();
        _payments.Live = new LiveOrderPayment(Guid.NewGuid(), OrderPaymentStatus.ActionRequired, false);

        (await Apply()).Change.ShouldBe(PromoCodeChange.PaymentStarted);
        (await Remove()).Change.ShouldBe(PromoCodeChange.PaymentStarted);

        _promoCodes.Requests.Count.ShouldBe(1);
        _order.Total.ShouldBe(M(243m));
    }

    [Fact]
    public async Task F153_an_order_past_payment_keeps_its_price()
    {
        _order.StartBooking("payment-1", new TransitionContext(OrderTests.Now.AddMinutes(1), "customer"));

        (await Apply()).Change.ShouldBe(PromoCodeChange.NotAwaitingPayment);

        (_promoCodes.Requests.Count, _order.Total).ShouldBe((0, M(270m)));
    }

    [Fact]
    public async Task F150_codes_that_cannot_be_read_leave_the_order_as_it_was()
    {
        _promoCodes.Next = null;

        await Should.ThrowAsync<PricingUnavailableException>(() => Apply());

        (_store.Saves, _order.Total).ShouldBe((0, M(270m)));
    }

    [Fact]
    public async Task Removing_the_code_gives_the_use_back_in_the_same_save_and_repeating_it_does_nothing()
    {
        await Apply();

        (await Remove()).Change.ShouldBe(PromoCodeChange.Done);
        (await Remove()).Change.ShouldBe(PromoCodeChange.Done);

        _order.Total.ShouldBe(M(270m));
        var removed = _store.Published.ShouldHaveSingleItem().ShouldBeOfType<OrderPromoCodeRemoved>();
        (removed.OrderId, removed.OrderRevision).ShouldBe((_order.Id, _order.Revision));
    }

    [Fact]
    public async Task F150_a_lost_save_on_an_order_without_a_code_gives_the_use_back()
    {
        var stored = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        (_store.StoredMeanwhile, _store.FailNextSaves) = (stored, 1);

        var result = await Apply();

        result.Change.ShouldBe(PromoCodeChange.TryAgain);
        _store.Published.ShouldHaveSingleItem().ShouldBeOfType<OrderPromoCodeRemoved>().OrderRevision.ShouldBe(stored.Revision);
    }

    [Fact]
    public async Task F146_a_lost_save_to_the_same_code_applied_in_parallel_is_done()
    {
        var stored = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        stored.ApplyDiscount(stored.Items[0].Id, "SUMMER10", _redemption, M(27m), new TransitionContext(OrderTests.Now, "customer"));
        (_store.StoredMeanwhile, _store.FailNextSaves) = (stored, 1);

        var result = await Apply();

        (result.Change, result.Order).ShouldBe((PromoCodeChange.Done, stored));
        _store.Published.ShouldBeEmpty();
    }
}
