using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>ADR 0038 maker-checker (F-67, F-39): every legal and illegal transition of a pricing change.</summary>
public sealed class PricingChangeTests
{
    private const string _makerAccount = "0c0de000-0000-4000-8000-0000000000b1";
    private const string _checkerAccount = "0c0de000-0000-4000-8000-0000000000b2";

    [Fact]
    public void The_requester_cannot_approve_their_own_change_by_staff_id()
    {
        var change = Create();

        change.Approve("maker", _checkerAccount, "TICKET-2", Now, null, null).Error.ShouldBe(PricingError.SelfApproval);
        change.Status.ShouldBe(PricingChangeStatus.Pending);
    }

    [Fact]
    public void The_requester_cannot_approve_their_own_change_from_another_staff_id_on_the_same_account()
    {
        var change = Create();

        change.Approve("someone-else", _makerAccount, "TICKET-2", Now, null, null).Error.ShouldBe(PricingError.SelfApproval);
        change.Approve("someone-else", _makerAccount.ToUpperInvariant(), "TICKET-2", Now, null, null).Error.ShouldBe(PricingError.SelfApproval);
        change.Status.ShouldBe(PricingChangeStatus.Pending);
    }

    [Fact]
    public void A_different_staff_member_approves_a_creation_which_creates_the_rule()
    {
        var scope = Scope(origin: "TUN", destination: "CDG");
        var change = Proposal(PricingChangeKind.Create, scope, Terms(scope, percent: 5, perBooking: 3));

        var approved = change.Approve("checker", _checkerAccount, "TICKET-2", Now.AddHours(1), null, null);

        approved.IsSuccess.ShouldBeTrue();
        change.Status.ShouldBe(PricingChangeStatus.Approved);
        (change.DecidedBy, change.DecidedAt).ShouldBe(("checker", (DateTimeOffset?)Now.AddHours(1)));
        var rule = approved.Value;
        (rule.Version, rule.Scope, rule.Terms, rule.LastChangeId, rule.IsActive).ShouldBe((1, scope, Terms(scope, percent: 5, perBooking: 3), change.Id, true));
    }

    [Fact]
    public void Approval_is_refused_after_seven_days()
    {
        var change = Create();

        change.Approve("checker", _checkerAccount, "TICKET-2", Now + PricingChange.ApprovalWindow + TimeSpan.FromSeconds(1), null, null)
            .Error.ShouldBe(PricingError.Expired);
        change.Approve("checker", _checkerAccount, "TICKET-2", Now + PricingChange.ApprovalWindow, null, null).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_change_is_decided_only_once()
    {
        var change = Create();
        change.Reject("checker", _checkerAccount, "TICKET-2", Now).IsSuccess.ShouldBeTrue();

        change.Approve("checker", _checkerAccount, "TICKET-2", Now, null, null).Error.ShouldBe(PricingError.AlreadyDecided);
        change.Reject("checker", _checkerAccount, "TICKET-2", Now).Error.ShouldBe(PricingError.AlreadyDecided);
        change.Withdraw("maker", "TICKET-2", Now).Error.ShouldBe(PricingError.AlreadyDecided);
        change.Expire(Now.AddDays(30)).Error.ShouldBe(PricingError.AlreadyDecided);
        change.Status.ShouldBe(PricingChangeStatus.Rejected);
    }

    [Fact]
    public void The_requester_cannot_reject_their_own_change()
    {
        var change = Create();

        change.Reject("maker", _makerAccount, "TICKET-2", Now).Error.ShouldBe(PricingError.SelfApproval);
        change.Reject("x", _makerAccount, "TICKET-2", Now).Error.ShouldBe(PricingError.SelfApproval);
        change.Status.ShouldBe(PricingChangeStatus.Pending);
    }

    [Fact]
    public void Only_the_requester_withdraws()
    {
        var change = Create();

        change.Withdraw("checker", "TICKET-2", Now).Error.ShouldBe(PricingError.WithdrawalOnly);
        change.Withdraw("maker", "TICKET-2", Now).IsSuccess.ShouldBeTrue();
        change.Status.ShouldBe(PricingChangeStatus.Withdrawn);
    }

    [Fact]
    public void The_system_expires_a_pending_change_only_after_its_window()
    {
        var change = Create();

        change.Expire(Now + PricingChange.ApprovalWindow).Error.ShouldBe(PricingError.AlreadyDecided);
        change.Status.ShouldBe(PricingChangeStatus.Pending);
        change.Expire(Now + PricingChange.ApprovalWindow + TimeSpan.FromMinutes(1)).IsSuccess.ShouldBeTrue();
        (change.Status, change.DecidedBy).ShouldBe((PricingChangeStatus.Expired, "system"));
    }

    [Fact]
    public void A_creation_is_refused_when_the_scope_already_has_an_active_rule()
    {
        var scope = Scope();
        var existing = Rule(scope, Terms(scope, percent: 1));
        var change = Proposal(PricingChangeKind.Create, scope, Terms(scope, percent: 2));

        change.Approve("checker", _checkerAccount, "TICKET-2", Now, null, existing).Error.ShouldBe(PricingError.RuleExists);
        change.Status.ShouldBe(PricingChangeStatus.Pending);
    }

    [Fact]
    public void An_update_sets_the_terms_and_the_next_version()
    {
        var scope = Scope();
        var rule = Rule(scope, Terms(scope, percent: 1));
        var change = Proposal(PricingChangeKind.Update, scope, Terms(scope, percent: 4, fixedMarkup: 2), rule.Id, 1);

        change.Approve("checker", _checkerAccount, "TICKET-2", Now, rule, rule).IsSuccess.ShouldBeTrue();

        (rule.Version, rule.Terms, rule.LastChangeId).ShouldBe((2, Terms(scope, percent: 4, fixedMarkup: 2), change.Id));
    }

    [Fact]
    public void An_update_from_a_stale_version_is_refused_and_changes_nothing()
    {
        var scope = Scope();
        var rule = Rule(scope, Terms(scope, percent: 1));
        Proposal(PricingChangeKind.Update, scope, Terms(scope, percent: 2), rule.Id, 1).Approve("checker", _checkerAccount, "T-1", Now, rule, rule).IsSuccess.ShouldBeTrue();
        var stale = Proposal(PricingChangeKind.Update, scope, Terms(scope, percent: 9), rule.Id, 1);

        stale.Approve("checker", _checkerAccount, "TICKET-2", Now, rule, rule).Error.ShouldBe(PricingError.StaleProposal);

        (stale.Status, rule.Version, rule.Terms.MarkupPercent).ShouldBe((PricingChangeStatus.Pending, 2, 2m));
    }

    [Fact]
    public void A_retirement_retires_the_rule_and_a_retired_rule_cannot_change_again()
    {
        var scope = Scope();
        var rule = Rule(scope, Terms(scope, percent: 1));
        var retire = Proposal(PricingChangeKind.Retire, scope, null, rule.Id, 1);

        retire.Approve("checker", _checkerAccount, "TICKET-2", Now.AddHours(2), rule, rule).IsSuccess.ShouldBeTrue();

        (rule.IsActive, rule.RetiredAt, rule.LastChangeId).ShouldBe((false, (DateTimeOffset?)Now.AddHours(2), retire.Id));
        Proposal(PricingChangeKind.Update, scope, Terms(scope, percent: 2), rule.Id, 1)
            .Approve("checker", _checkerAccount, "TICKET-3", Now, rule, null).Error.ShouldBe(PricingError.StaleProposal);
    }

    [Fact]
    public void An_update_needs_its_own_rule()
    {
        var scope = Scope();
        var other = Rule(scope, Terms(scope));
        var change = Proposal(PricingChangeKind.Update, scope, Terms(scope, percent: 2), Guid.NewGuid(), 1);

        change.Approve("checker", _checkerAccount, "TICKET-2", Now, other, other).Error.ShouldBe(PricingError.StaleProposal);
        change.Approve("checker", _checkerAccount, "TICKET-2", Now, null, null).Error.ShouldBe(PricingError.StaleProposal);
    }

    [Fact]
    public void A_proposal_must_have_the_shape_of_its_kind()
    {
        var scope = Scope();

        Should.Throw<ArgumentException>(() => Proposal(PricingChangeKind.Create, scope, null));
        Should.Throw<ArgumentException>(() => Proposal(PricingChangeKind.Create, scope, Terms(scope), Guid.NewGuid(), 1));
        Should.Throw<ArgumentException>(() => Proposal(PricingChangeKind.Update, scope, Terms(scope)));
        Should.Throw<ArgumentException>(() => Proposal(PricingChangeKind.Retire, scope, Terms(scope), Guid.NewGuid(), 1));
    }

    private static PricingChange Create()
    {
        var scope = Scope(PricingProduct.Hotel);
        return Proposal(PricingChangeKind.Create, scope, Terms(scope, percent: 3));
    }
}
