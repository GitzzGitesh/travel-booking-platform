using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>Holding a use of a code for an order, and what Orders' events do to it (ADR 0054): F-146..F-150, F-152.</summary>
public sealed class PromoCodeReservationTests
{
    private readonly FakePromoCodeStore _store = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly Guid _order = Guid.NewGuid();

    private PromoCode Live(string code = "SUMMER10", PromoTerms? terms = null, bool listed = false)
    {
        var promo = PromoCodeTests.Code(code: code, terms: terms, listed: listed);
        _store.Codes.Add(promo);
        return promo;
    }

    private Task<Result<PromoReservation, PromoRejection>> Reserve(
        string code = "SUMMER10", decimal total = 100m, Guid? order = null, string customer = "cust-1", int revision = 1, PricingProduct product = PricingProduct.Flight) =>
        new PromoCodeReservations(_store, _clock).ReserveAsync(new(order ?? _order, revision, customer, code, product, Eur(total)), TestContext.Current.CancellationToken);

    private PromoRedemptionSettlement Settlement() => new(_store, _clock, NullLogger<PromoRedemptionSettlement>.Instance);

    private Task Settled(BookingOutcome outcome, Guid? redemption) => Settlement().HandleAsync(
        new OrderBookingSettled(Guid.NewGuid(), Now, _order, outcome, [], null, null, null, redemption), TestContext.Current.CancellationToken);

    private Task Removed(int revision) => Settlement().HandleAsync(new OrderPromoCodeRemoved(Guid.NewGuid(), Now, _order, revision, null), TestContext.Current.CancellationToken);

    private Task Abandoned() => Settlement().HandleAsync(new OrderAbandoned(Guid.NewGuid(), Now, _order, null), TestContext.Current.CancellationToken);

    [Fact]
    public async Task F146_repeating_it_holds_one_use_and_computes_the_discount_for_the_total_now()
    {
        var code = Live();

        var first = (await Reserve(" summer10 ")).Value;
        var again = (await Reserve(total: 250m, revision: 4)).Value;

        first.ShouldBe(new PromoReservation(first.RedemptionId, "SUMMER10", Eur(10m)));
        again.ShouldBe(new PromoReservation(first.RedemptionId, "SUMMER10", Eur(25m)));
        code.UsesHeld.ShouldBe(1);
        _store.Redemptions.ShouldHaveSingleItem().OrderRevision.ShouldBe(4);
    }

    [Fact]
    public async Task F146_another_code_takes_the_first_ones_place_and_a_refused_one_changes_nothing()
    {
        var (first, second) = (Live(), Live("WINTER20", PromoCodeTests.Terms(value: 20m)));
        await Reserve();

        (await Reserve("NOSUCH")).Error.ShouldBe(PromoRejection.Invalid);
        (first.UsesHeld, second.UsesHeld).ShouldBe((1, 0));

        (await Reserve("WINTER20")).Value.Discount.ShouldBe(Eur(20m));
        (first.UsesHeld, second.UsesHeld).ShouldBe((0, 1));
        _store.Redemptions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Unknown_proposed_retired_ended_not_started_and_full_codes_get_one_and_the_same_answer()
    {
        _store.Codes.AddRange([PromoCodeTests.Code(PromoCodeStatus.Proposed, "PROPOSED"), PromoCodeTests.Code(PromoCodeStatus.Retired, "RETIRED")]);
        Live("FULL", PromoCodeTests.Terms(maxUses: 1));
        await Reserve("FULL", order: Guid.NewGuid(), customer: "cust-2");
        Live("LATER", PromoTerms.Create(PromoProduct.Any, "EUR", PromoDiscountKind.Percent, 10m, null, null, Now.AddDays(1), Now.AddDays(2), 9, 1));
        Live("ENDED", PromoTerms.Create(PromoProduct.Any, "EUR", PromoDiscountKind.Percent, 10m, null, null, Now.AddDays(-2), Now, 9, 1));

        foreach (var code in new[] { "NOSUCH", "x", "PROPOSED", "RETIRED", "FULL", "LATER", "ENDED" })
        {
            (await Reserve(code, product: PricingProduct.Hotel)).Error.ShouldBe(PromoRejection.Invalid, code);
        }
    }

    [Fact]
    public async Task F147_a_customer_is_held_to_their_limit_until_a_use_is_given_back()
    {
        Live();
        await Reserve();
        var other = Guid.NewGuid();

        (await Reserve(order: other)).Error.ShouldBe(PromoRejection.AlreadyUsed);
        (await Reserve(order: other, customer: "cust-2")).IsSuccess.ShouldBeTrue();
        await Abandoned();
        (await Reserve(order: Guid.NewGuid())).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task A_code_already_held_keeps_its_terms_when_it_ends_or_is_retired()
    {
        var code = Live(terms: PromoCodeTests.Terms(maxUses: 1));
        await Reserve();
        code.Retire("checker", Now);
        _clock.Advance(TimeSpan.FromDays(60));

        (await Reserve()).Value.Discount.ShouldBe(Eur(10m));
    }

    [Fact]
    public async Task F150_codes_that_cannot_be_read_or_keep_changing_fail_closed()
    {
        Live();
        _store.ReadFailure = new InvalidOperationException("The database is down.");
        await Should.ThrowAsync<PricingUnavailableException>(() => Reserve());

        _store.ReadFailure = null;
        _store.SavesFail = true;
        await Should.ThrowAsync<PricingUnavailableException>(() => Reserve());
        _store.SaveAttempts.ShouldBe(PromoCodeReservations.Attempts);
        _store.Redemptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(BookingOutcome.Confirmed)]
    [InlineData(BookingOutcome.PartiallyConfirmed)]
    public async Task A_booked_order_redeems_its_use_once(BookingOutcome outcome)
    {
        var code = Live();
        var id = (await Reserve()).Value.RedemptionId;

        await Settled(outcome, id);
        await Settled(outcome, id);
        await Abandoned(); // out of order: never given back once redeemed
        await Removed(99);

        (_store.Redemptions[0].Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Redeemed, 1));
    }

    [Fact]
    public async Task F148_an_order_not_booked_abandoned_or_charged_without_the_discount_gives_its_use_back_once()
    {
        foreach (var settle in new Func<Task>[] { () => Settled(BookingOutcome.NotBooked, null), Abandoned, () => Settled(BookingOutcome.Confirmed, null) })
        {
            _store.Codes.Clear();
            _store.Redemptions.Clear();
            var code = Live();
            await Reserve();

            await settle();
            await settle();

            (_store.Redemptions[0].Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Released, 0));
        }
    }

    [Fact]
    public async Task F148_a_late_removal_never_gives_back_a_use_taken_after_it()
    {
        var code = Live();
        await Reserve(revision: 2);
        // Removed (the order's revision 3), and applied again before that event is handled.
        await Reserve(revision: 3);

        await Removed(3);
        code.UsesHeld.ShouldBe(1);

        await Removed(4);
        code.UsesHeld.ShouldBe(0);
    }

    [Fact]
    public async Task A_late_settlement_redeems_a_released_use_and_one_without_any_use_is_ignored()
    {
        var code = Live();
        var id = (await Reserve()).Value.RedemptionId;
        await Settled(BookingOutcome.NotBooked, null);

        await Settled(BookingOutcome.Confirmed, id); // ADR 0040: found booked later, accepted and charged

        (_store.Redemptions[0].Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Redeemed, 1));
        _store.Redemptions.Clear();
        await Settled(BookingOutcome.Confirmed, Guid.NewGuid());
        await Abandoned();
        _store.Redemptions.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_settlement_that_loses_a_race_fails_so_the_event_comes_again()
    {
        Live();
        await Reserve();
        _store.SavesFail = true;

        await Should.ThrowAsync<InvalidOperationException>(Abandoned);
    }

    // ---------- The coupon list (ADR 0058) ----------

    private Task<IReadOnlyList<PromoOffer>> Offers(decimal total = 100m) =>
        new PromoCodeReservations(_store, _clock).ListOffersAsync(new(_order, "cust-1", PricingProduct.Flight, Eur(total)), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Only_listed_codes_that_would_work_on_the_order_are_offered_largest_discount_first()
    {
        Live("PRIVATE50", PromoCodeTests.Terms(value: 50m)); // works, but staff never chose to show it
        Live("TEN", listed: true);
        Live("TWENTY", PromoCodeTests.Terms(PromoDiscountKind.Fixed, 20m), listed: true);
        Live("HOTELS", PromoCodeTests.Terms(product: PromoProduct.Hotel), listed: true);
        Live("BIGSPEND", PromoCodeTests.Terms(minimum: 500m), listed: true);
        Live("DINARS", PromoCodeTests.Terms(currency: "TND"), listed: true);
        _store.Codes.Add(PromoCodeTests.Code(PromoCodeStatus.Proposed, "WAITING", listed: true));
        _store.Codes.Add(PromoCodeTests.Code(PromoCodeStatus.Retired, "ENDED", listed: true));

        var offers = await Offers();

        offers.Select(o => (o.Code, o.Discount, o.Percent)).ShouldBe([("TWENTY", Eur(20m), null), ("TEN", Eur(10m), 10m)]);
        _store.SaveAttempts.ShouldBe(0); // a read: nothing is held
    }

    [Fact]
    public async Task A_code_the_customer_used_up_on_another_order_is_not_offered_but_their_applied_one_stays()
    {
        Live(listed: true);
        await Reserve();
        (await Offers()).ShouldHaveSingleItem();

        await Reserve(order: Guid.NewGuid(), customer: "cust-1"); // refused: this order holds the one use
        _store.Redemptions.Clear();
        await Reserve(order: Guid.NewGuid());

        (await Offers()).ShouldBeEmpty();
    }

    [Fact]
    public async Task F150_a_list_that_cannot_be_read_says_so()
    {
        _store.ReadFailure = new InvalidOperationException("down");

        await Should.ThrowAsync<PricingUnavailableException>(() => Offers());
    }

    [Fact]
    public async Task A_listed_proposal_says_so_in_the_audit_and_is_another_proposal_under_the_same_key()
    {
        var proposed = await Propose(Proposal() with { Listed = true });

        proposed.Code!.Listed.ShouldBeTrue();
        _store.SavedAudit.ShouldHaveSingleItem().After!.ShouldContain(" listed");
        (await Propose(Proposal())).Outcome.ShouldBe(PromoCodeOutcome.IdempotencyConflict);
    }

    // ---------- Staff: propose, decide, withdraw, retire ----------

    private PromoCodeHandler Handler() => new(_store, _clock, NullLogger<PromoCodeHandler>.Instance);

    private static readonly AuditSource _source = new("trace-1", null, null);
    private static readonly PricingActor _maker = new("maker", "account-1");
    private static readonly PricingActor _checker = new("checker", "account-2");

    private static ProposePromoCode Proposal(string code = "SPRING15", decimal value = 15m, string key = "key-1", DateTimeOffset? until = null) => new(
        code, PromoProduct.Any, "EUR", PromoDiscountKind.Percent, value, null, null, Now, until ?? Now.AddDays(30), 10, 1, "TICKET-1", key, _maker, _source);

    private Task<(PromoCodeOutcome Outcome, PromoCode? Code)> Propose(ProposePromoCode command) => Handler().ProposeAsync(command, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_proposal_is_replayed_by_its_key_and_conflicts_with_another_one_under_it()
    {
        var first = await Propose(Proposal());

        (first.Outcome, first.Code!.Status).ShouldBe((PromoCodeOutcome.Done, PromoCodeStatus.Proposed));
        var replay = await Propose(Proposal("spring15", value: 15.00m)); // the same proposal, written differently
        (replay.Outcome, replay.Code!.Id).ShouldBe((PromoCodeOutcome.Replayed, first.Code.Id));
        (await Propose(Proposal(value: 16m))).Outcome.ShouldBe(PromoCodeOutcome.IdempotencyConflict);
        (await Propose(Proposal(key: "key-2"))).Outcome.ShouldBe(PromoCodeOutcome.Exists);
        (await Propose(Proposal("OTHER15", key: "key-3", until: Now))).Outcome.ShouldBe(PromoCodeOutcome.Invalid);
        (await Propose(Proposal("OTHER15", key: ""))).Outcome.ShouldBe(PromoCodeOutcome.Invalid);
        _store.SavedAudit.ShouldHaveSingleItem().Action.ShouldBe(PromoCodeHandler.ProposeAction);
    }

    [Fact]
    public async Task A_lapsed_proposal_makes_room_for_a_new_one()
    {
        var old = (await Propose(Proposal())).Code!;
        _clock.Advance(PromoCode.ApprovalWindow + TimeSpan.FromMinutes(1));

        (await Propose(Proposal(key: "key-2"))).Outcome.ShouldBe(PromoCodeOutcome.Done);

        old.Status.ShouldBe(PromoCodeStatus.Lapsed);
        _store.SavedAudit.Select(a => a.Action).ShouldBe([PromoCodeHandler.ProposeAction, PromoCodeHandler.LapseAction, PromoCodeHandler.ProposeAction]);
    }

    [Fact]
    public async Task F152_maker_checker_and_every_step_audited()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = (await Propose(Proposal())).Code!.Id;

        (await Handler().DecideAsync(id, true, "TICKET-2", _maker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.SelfApproval);
        (await Handler().WithdrawAsync(id, "TICKET-2", _checker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.WithdrawalOnly);
        (await Handler().DecideAsync(id, true, "TICKET-2", _checker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.Done);
        (await Handler().DecideAsync(id, false, "TICKET-2", _checker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.IllegalState);
        (await Handler().RetireAsync(id, "TICKET-3", _maker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.Done);
        (await Handler().RetireAsync(Guid.NewGuid(), "TICKET-3", _maker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.NotFound);
        (await Handler().RetireAsync(id, " ", _maker, _source, ct)).Outcome.ShouldBe(PromoCodeOutcome.Invalid);

        _store.SavedAudit.Select(a => a.Action).ShouldBe([PromoCodeHandler.ProposeAction, PromoCodeHandler.ApproveAction, PromoCodeHandler.RetireAction]);
    }
}
