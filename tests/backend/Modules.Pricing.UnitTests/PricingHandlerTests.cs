using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>ADR 0038: proposals and decisions (idempotency, one pending per scope, audit in the same save) and fail-closed pricing (F-06).</summary>
public sealed class PricingHandlerTests
{
    private static readonly AuditSource _source = new("trace-1", "203.0.113.7", "tests");
    private static readonly PricingActor _maker = new("maker", "0c0de000-0000-4000-8000-0000000000b1");
    private static readonly PricingActor _checker = new("checker", "0c0de000-0000-4000-8000-0000000000b2");

    private readonly FakePricingStore _store = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly RecordingLogger _logger = new();

    [Fact]
    public async Task Pricing_fails_closed_when_the_rules_cannot_be_read()
    {
        _store.ReadFailure = new InvalidOperationException("database unavailable");

        var thrown = await Should.ThrowAsync<PricingUnavailableException>(
            () => new CustomerPricing(_store).PriceAsync([PriceRequest.ForHotel(Eur(100))], TestContext.Current.CancellationToken));

        thrown.ShouldBeAssignableTo<TryAgainException>(); // the Api answers 503 try-again, never zero charges
    }

    [Fact]
    public async Task A_whole_batch_is_priced_with_one_read_each_request_with_its_own_rule()
    {
        var flight = Scope();
        var hotel = Scope(PricingProduct.Hotel);
        _store.Rules.Add(Rule(flight, Terms(flight, perBooking: 5)));
        _store.Rules.Add(Rule(hotel, Terms(hotel, percent: 10)));

        var charges = await new CustomerPricing(_store).PriceAsync(
            [PriceRequest.ForFlight(Eur(100), 1, "TUN", "CDG", null, null), PriceRequest.ForHotel(Eur(200)), PriceRequest.ForHotel(Tnd(200))],
            TestContext.Current.CancellationToken);

        _store.RuleReads.ShouldBe(1);
        charges.Select(c => c.CustomerTotal).ShouldBe([Eur(105), Eur(220), Tnd(200)]);
    }

    [Fact]
    public async Task A_proposal_is_saved_with_its_audit_entry()
    {
        var (outcome, change) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.Done);
        _store.Changes.ShouldHaveSingleItem().ShouldBe(change);
        var audit = _store.SavedAudit.ShouldHaveSingleItem();
        (audit.Action, audit.Actor, audit.Target).ShouldBe((PricingChangeHandler.ProposeAction, "staff:maker", $"pricing-change:{change!.Id}"));
        audit.After!.ShouldContain("markup 5% + 0");
    }

    [Fact]
    public async Task The_same_key_and_proposal_replays_and_another_proposal_under_it_conflicts()
    {
        var first = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);

        var replay = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);
        var other = await Handler().ProposeAsync(Create() with { MarkupPercent = 6 }, TestContext.Current.CancellationToken);

        (replay.Outcome, replay.Change!.Id).ShouldBe((PricingOutcome.Replayed, first.Change!.Id));
        other.Outcome.ShouldBe(PricingOutcome.IdempotencyConflict);
        _store.Changes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_second_proposal_for_a_scope_waits_for_the_first_decision()
    {
        await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);

        var (outcome, _) = await Handler().ProposeAsync(Create() with { IdempotencyKey = "key-2", Actor = _checker }, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.PendingExists);
    }

    [Fact]
    public async Task A_pending_proposal_past_its_window_is_expired_by_the_next_one_and_audited()
    {
        var (_, old) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);
        _clock.Advance(PricingChange.ApprovalWindow + TimeSpan.FromMinutes(1));

        var (outcome, change) = await Handler().ProposeAsync(Create() with { IdempotencyKey = "key-2" }, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.Done);
        old!.Status.ShouldBe(PricingChangeStatus.Expired);
        change!.Status.ShouldBe(PricingChangeStatus.Pending);
        _store.SavedAudit.Select(a => (a.Action, a.Actor)).ShouldBe(
            [(PricingChangeHandler.ProposeAction, "staff:maker"), (PricingChangeHandler.ExpireAction, "system"), (PricingChangeHandler.ProposeAction, "staff:maker")]);
    }

    [Fact]
    public async Task A_creation_for_a_scope_with_an_active_rule_is_refused_at_once()
    {
        var scope = Scope(origin: "TUN", destination: "CDG");
        _store.Rules.Add(Rule(scope, Terms(scope)));

        (await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken)).Outcome.ShouldBe(PricingOutcome.RuleExists);
    }

    [Fact]
    public async Task An_update_from_a_stale_version_is_refused_at_once()
    {
        var scope = Scope(origin: "TUN", destination: "CDG");
        var rule = Rule(scope, Terms(scope));
        rule.Update(Terms(scope, percent: 1), Guid.NewGuid());
        _store.Rules.Add(rule);

        var (outcome, _) = await Handler().ProposeAsync(Create() with { Kind = PricingChangeKind.Update, RuleId = rule.Id, BaseVersion = 1 }, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.StaleProposal);
    }

    [Fact]
    public async Task Invalid_terms_are_refused_and_nothing_is_saved()
    {
        var (outcome, _) = await Handler().ProposeAsync(Create() with { MarkupPercent = -1 }, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.Invalid);
        _store.Saves.ShouldBe(0);
    }

    [Fact]
    public async Task Self_approval_is_refused_as_a_security_event_and_nothing_is_applied()
    {
        var (_, change) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);

        var (outcome, _) = await Handler().DecideAsync(change!.Id, approve: true, "TICKET-2", _maker with { StaffId = "other-id" }, _source, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.SelfApproval);
        _store.Rules.ShouldBeEmpty();
        _store.Saves.ShouldBe(1); // the proposal only
        _logger.Events.ShouldContain("PricingChangeRefused");
    }

    [Fact]
    public async Task An_approval_creates_the_rule_in_the_same_save_as_its_audit()
    {
        var (_, change) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);

        var (outcome, decided) = await Handler().DecideAsync(change!.Id, approve: true, "TICKET-2", _checker, _source, TestContext.Current.CancellationToken);

        (outcome, decided!.Status).ShouldBe((PricingOutcome.Done, PricingChangeStatus.Approved));
        var rule = _store.Rules.ShouldHaveSingleItem();
        rule.LastChangeId.ShouldBe(change.Id);
        _store.SavedAudit[^1].Action.ShouldBe(PricingChangeHandler.ApproveAction);
        _store.SavedAudit[^1].After!.ShouldContain($"rule:{rule.Id} v1");
        _store.Saves.ShouldBe(2);
    }

    [Fact]
    public async Task A_concurrent_decision_saves_nothing_and_answers_conflict()
    {
        var (_, change) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);
        _store.FailNextSave = true;

        var (outcome, _) = await Handler().DecideAsync(change!.Id, approve: true, "TICKET-2", _checker, _source, TestContext.Current.CancellationToken);

        outcome.ShouldBe(PricingOutcome.Conflict);
        _store.Rules.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_rejection_and_a_withdrawal_are_audited_and_only_the_requester_withdraws()
    {
        var (_, rejected) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);
        (await Handler().DecideAsync(rejected!.Id, approve: false, "TICKET-2", _checker, _source, TestContext.Current.CancellationToken)).Outcome.ShouldBe(PricingOutcome.Done);
        var (_, withdrawn) = await Handler().ProposeAsync(Create() with { IdempotencyKey = "key-2" }, TestContext.Current.CancellationToken);

        (await Handler().WithdrawAsync(withdrawn!.Id, "TICKET-3", _checker, _source, TestContext.Current.CancellationToken)).Outcome.ShouldBe(PricingOutcome.WithdrawalOnly);
        (await Handler().WithdrawAsync(withdrawn.Id, "TICKET-3", _maker, _source, TestContext.Current.CancellationToken)).Outcome.ShouldBe(PricingOutcome.Done);

        _store.SavedAudit.Select(a => a.Action).ShouldBe(
            [PricingChangeHandler.ProposeAction, PricingChangeHandler.RejectAction, PricingChangeHandler.ProposeAction, PricingChangeHandler.WithdrawAction]);
        _logger.Events.ShouldContain("PricingChangeRefused");
    }

    [Fact]
    public async Task Deciding_twice_is_refused()
    {
        var (_, change) = await Handler().ProposeAsync(Create(), TestContext.Current.CancellationToken);
        await Handler().DecideAsync(change!.Id, approve: true, "TICKET-2", _checker, _source, TestContext.Current.CancellationToken);

        (await Handler().DecideAsync(change.Id, approve: true, "TICKET-2", _checker, _source, TestContext.Current.CancellationToken)).Outcome
            .ShouldBe(PricingOutcome.AlreadyDecided);
        _store.Rules.Count.ShouldBe(1);
    }

    private PricingChangeHandler Handler() => new(_store, _clock, _logger);

    private static ProposePricingChange Create() => new(
        PricingChangeKind.Create, null, null, PricingProduct.Flight, "EUR", "TUN", "CDG", null, 5, 0, 2, 1, "TICKET-1", "key-1", _maker, _source);

    private sealed class RecordingLogger : ILogger<PricingChangeHandler>
    {
        public List<string> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Events.Add(eventId.Name ?? string.Empty);
    }
}
