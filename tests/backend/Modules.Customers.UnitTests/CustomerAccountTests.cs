using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.UnitTests;

/// <summary>
/// The customer's account (ADR 0051): profile and saved-traveller validation, the append-only marketing consent (F-127,
/// F-128) and the audit with field names only (F-129).
/// </summary>
public sealed class CustomerAccountTests
{
    private const string _customer = "c0ffee00000000000000000000000001";
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly AuditSource _source = new("trace-1", null, null);

    private readonly FakeTimeProvider _clock = new(_now);
    private readonly FakeAccountStore _store = new();

    // ---------- Profile ----------

    [Theory]
    [InlineData("Ada", "ada@example.com", "+21620123456", null)]
    [InlineData("علي", null, null, null)] // a display name may use any script
    [InlineData(null, null, "+21620123456", null)]
    [InlineData(" Ada", null, null, ProfileError.InvalidName)]
    [InlineData("Ada\u202E", null, null, ProfileError.InvalidName)] // a format character could disguise the text
    [InlineData("1234", null, null, ProfileError.InvalidName)]
    [InlineData(null, "not an email", null, ProfileError.InvalidEmail)]
    [InlineData(null, null, "020123456", ProfileError.InvalidPhone)] // E.164 only
    [InlineData(null, null, "+2162012345678901", ProfileError.InvalidPhone)]
    internal void A_profile_accepts_only_valid_fields(string? name, string? email, string? phone, ProfileError? expected)
    {
        var result = CustomerProfile.For(_customer, name, email, phone, _now);

        (result.IsSuccess ? (ProfileError?)null : result.Error).ShouldBe(expected);
    }

    [Fact]
    public void An_update_reports_the_names_of_changed_fields_only()
    {
        var profile = CustomerProfile.For(_customer, "Ada", "ada@example.com", null, _now).Value;

        var same = profile.Update("Ada", "ada@example.com", null, _now.AddMinutes(1));
        var changed = profile.Update("Ada", "ada@example.org", "+21620123456", _now.AddMinutes(2));

        same.Value.ShouldBeEmpty();
        changed.Value.ShouldBe([CustomerProfile.ContactEmailField, CustomerProfile.ContactPhoneField]);
        profile.UpdatedAt.ShouldBe(_now.AddMinutes(2));
        profile.ToString().ShouldNotContain("ada");
    }

    [Fact]
    public async Task Saving_a_profile_audits_field_names_never_values_and_an_unchanged_save_records_nothing()
    {
        var handler = ProfileHandler();

        (await handler.HandleAsync(new SaveProfile(_customer, "Ada", "ada@example.com", null, _source), Ct)).IsSuccess.ShouldBeTrue();
        (await handler.HandleAsync(new SaveProfile(_customer, "Ada", "ada@example.com", null, _source), Ct)).IsSuccess.ShouldBeTrue();

        var entry = _store.AuditEntries.ShouldHaveSingleItem();
        entry.Action.ShouldBe("customer.profile.updated");
        entry.After.ShouldBe("fields: displayName, contactEmail");
        entry.Target.ShouldBe($"customer:{_customer}");
        _store.Saves.ShouldBe(1);
    }

    [Fact]
    public async Task All_fields_empty_erases_the_profile_and_erasing_again_is_a_no_op()
    {
        var handler = ProfileHandler();
        (await handler.HandleAsync(new SaveProfile(_customer, "Ada", null, "+21620123456", _source), Ct)).IsSuccess.ShouldBeTrue();

        var erased = await handler.HandleAsync(new SaveProfile(_customer, null, null, null, _source), Ct);
        var again = await new EraseProfileHandler(_store, _clock).HandleAsync(_customer, _source, Ct);

        erased.Value.ShouldBe(ProfileState.Empty);
        again.IsSuccess.ShouldBeTrue();
        _store.Profiles.ShouldBeEmpty();
        _store.AuditEntries.Select(e => (e.Action, e.Before)).ShouldBe(
            [("customer.profile.updated", null), ("customer.profile.erased", "fields: displayName, contactPhone")]);
    }

    // ---------- Saved travellers ----------

    [Theory]
    [InlineData("Ada", "Lovelace", "1990-12-10", TravellerGender.Female, true)]
    [InlineData("Mary-Jane", "O'Neil", "1900-01-01", TravellerGender.Female, true)]
    [InlineData("Tom", "Baby", "2027-01-15", TravellerGender.Male, true)] // born today
    [InlineData("Ada", "Lovelace", "1899-12-31", TravellerGender.Female, false)]
    [InlineData("Ada", "Lovelace", "2027-01-17", TravellerGender.Female, false)] // in the future everywhere
    [InlineData("Ådå", "Lovelace", "1990-12-10", TravellerGender.Female, false)] // Latin letters, as at booking
    [InlineData("Ada", " Lovelace", "1990-12-10", TravellerGender.Female, false)]
    [InlineData("Ada", "Lovelace", "1990-12-10", (TravellerGender)7, false)]
    internal void A_saved_traveller_uses_the_booking_name_rule_a_date_of_birth_from_1900_not_in_the_future_and_a_defined_gender(
        string given, string surname, string born, TravellerGender gender, bool valid) =>
        new SavedTravellerDetails(given, surname, DateOnly.Parse(born, System.Globalization.CultureInfo.InvariantCulture), gender)
            .IsValid(_now).ShouldBe(valid);

    [Fact]
    public async Task A_saved_traveller_is_created_then_updated_with_its_consent_recorded_again()
    {
        var handler = TravellerHandler();
        var id = Guid.NewGuid();

        var created = await handler.HandleAsync(Traveller(id), Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        var updated = await handler.HandleAsync(Traveller(id, given: "Grace"), Ct);

        created.Value.Created.ShouldBeTrue();
        updated.Value.Created.ShouldBeFalse();
        var saved = _store.Travellers.ShouldHaveSingleItem();
        (saved.GivenNames, saved.ConsentedAt).ShouldBe(("Grace", _now.AddDays(1)));
        _store.AuditEntries.Select(e => e.After).ShouldBe([
            $"fields: givenNames, surname, dateOfBirth, gender; consent: {ConsentWordings.SavedTraveller.Version}",
            $"fields: givenNames; consent: {ConsentWordings.SavedTraveller.Version}"]);
        _store.AuditEntries.ShouldAllBe(e => !e.After!.Contains("Grace") && !e.After.Contains("Lovelace"));
    }

    [Fact]
    public async Task Another_customers_traveller_is_not_found_and_never_overwritten_or_deleted()
    {
        var id = Guid.NewGuid();
        (await TravellerHandler().HandleAsync(Traveller(id), Ct)).IsSuccess.ShouldBeTrue();

        var overwrite = await TravellerHandler().HandleAsync(Traveller(id, customer: "other", given: "Mallory"), Ct);
        var delete = await new DeleteSavedTravellerHandler(_store, _clock).HandleAsync("other", id, _source, Ct);

        overwrite.Error.ShouldBe(AccountFailure.NotFound);
        delete.Error.ShouldBe(AccountFailure.NotFound);
        _store.Travellers.ShouldHaveSingleItem().GivenNames.ShouldBe("Ada");
    }

    [Fact]
    public async Task The_tenth_saved_traveller_is_refused_and_an_outdated_consent_wording_records_nothing()
    {
        var handler = TravellerHandler();
        for (var i = 0; i < SavedTraveller.MaxPerCustomer; i++)
        {
            (await handler.HandleAsync(Traveller(Guid.NewGuid()), Ct)).IsSuccess.ShouldBeTrue();
        }

        var tenth = await handler.HandleAsync(Traveller(Guid.NewGuid()), Ct);
        var outdated = await handler.HandleAsync(Traveller(Guid.NewGuid(), version: "saved-traveller-2026-11-draft0"), Ct);

        tenth.Error.ShouldBe(AccountFailure.LimitReached);
        outdated.Error.ShouldBe(AccountFailure.WordingOutdated);
        _store.Travellers.Count.ShouldBe(SavedTraveller.MaxPerCustomer);
    }

    // ---------- Marketing consent ----------

    [Fact]
    public async Task Marketing_is_off_by_default_and_a_same_state_request_records_nothing()
    {
        _store.Profiles.Add(CustomerProfile.For(_customer, null, "ada@example.com", null, _now).Value);
        var handler = new SetMarketingConsentHandler(_store, _clock);
        var current = ConsentWordings.MarketingEmail.Version;

        var neverOptedIn = await handler.HandleAsync(_customer, optIn: false, current, Ct);
        var optIn = await handler.HandleAsync(_customer, optIn: true, current, Ct);
        var optInAgain = await handler.HandleAsync(_customer, optIn: true, current, Ct);
        var withdraw = await handler.HandleAsync(_customer, optIn: false, current, Ct);
        var withdrawAgain = await handler.HandleAsync(_customer, optIn: false, current, Ct);

        neverOptedIn.Value.ShouldBe(new MarketingConsentState(false, null, null));
        optIn.Value.ShouldBe(new MarketingConsentState(true, current, _now));
        optInAgain.Value.OptedIn.ShouldBeTrue();
        withdraw.Value.OptedIn.ShouldBeFalse();
        withdrawAgain.Value.OptedIn.ShouldBeFalse();
        _store.Consents.Select(c => c.OptedIn).ShouldBe([true, false]); // one record per change only
        _store.Consents.Select(c => c.Sequence).ShouldBe([1, 2]); // the unique place in the history
    }

    [Fact]
    public async Task F127_an_opt_in_against_an_outdated_wording_records_nothing_but_withdrawal_is_always_accepted()
    {
        _store.Profiles.Add(CustomerProfile.For(_customer, null, "ada@example.com", null, _now).Value);
        var handler = new SetMarketingConsentHandler(_store, _clock);
        (await handler.HandleAsync(_customer, optIn: true, ConsentWordings.MarketingEmail.Version, Ct)).IsSuccess.ShouldBeTrue();

        var outdatedOptIn = await handler.HandleAsync(_customer, optIn: true, "marketing-email-2026-11-draft0", Ct);
        var outdatedWithdrawal = await handler.HandleAsync(_customer, optIn: false, "marketing-email-2026-11-draft0", Ct);

        outdatedOptIn.Error.ShouldBe(AccountFailure.WordingOutdated);
        outdatedWithdrawal.Value.OptedIn.ShouldBeFalse();
        _store.Consents.Select(c => (c.OptedIn, c.WordingVersion)).ShouldBe(
            [(true, ConsentWordings.MarketingEmail.Version), (false, ConsentWordings.MarketingEmail.Version)]);
    }

    [Fact]
    public async Task An_opt_in_needs_a_contact_email_on_the_profile()
    {
        var handler = new SetMarketingConsentHandler(_store, _clock);

        var result = await handler.HandleAsync(_customer, optIn: true, ConsentWordings.MarketingEmail.Version, Ct);

        result.Error.ShouldBe(AccountFailure.ContactEmailRequired);
        _store.Consents.ShouldBeEmpty();
    }

    // ---------- Helpers ----------

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SaveProfileHandler ProfileHandler() => new(_store, new EraseProfileHandler(_store, _clock), _clock);

    private SaveSavedTravellerHandler TravellerHandler() => new(_store, _clock);

    private static SaveSavedTraveller Traveller(Guid id, string customer = _customer, string given = "Ada", string? version = null) =>
        new(customer, id, new SavedTravellerDetails(given, "Lovelace", new DateOnly(1990, 12, 10), TravellerGender.Female),
            version ?? ConsentWordings.SavedTraveller.Version, _source);

    private sealed class FakeAccountStore : ICustomerAccountStore
    {
        private readonly List<AuditEntry> _pendingAudit = [];

        public List<CustomerProfile> Profiles { get; } = [];

        public List<SavedTraveller> Travellers { get; } = [];

        public List<MarketingConsentRecord> Consents { get; } = [];

        public List<AuditEntry> AuditEntries { get; } = [];

        public int Saves { get; private set; }

        public Task<CustomerProfile?> FindProfileAsync(string customerId, CancellationToken cancellationToken) =>
            Task.FromResult(Profiles.SingleOrDefault(p => p.CustomerId == customerId));

        public void AddProfile(CustomerProfile profile) => Profiles.Add(profile);

        public void RemoveProfile(CustomerProfile profile) => Profiles.Remove(profile);

        public Task<MarketingConsentRecord?> FindLatestConsentAsync(string customerId, ConsentChannel channel, CancellationToken cancellationToken) =>
            Task.FromResult(Consents.LastOrDefault(c => c.CustomerId == customerId && c.Channel == channel));

        public void AddConsent(MarketingConsentRecord record) => Consents.Add(record);

        public Task<SavedTraveller?> FindTravellerAsync(Guid travellerId, CancellationToken cancellationToken) =>
            Task.FromResult(Travellers.SingleOrDefault(t => t.Id == travellerId));

        public Task<IReadOnlyList<SavedTraveller>> ListTravellersAsync(string customerId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SavedTraveller>>([.. Travellers.Where(t => t.CustomerId == customerId).OrderByDescending(t => t.CreatedAt)]);

        public Task<int> CountTravellersAsync(string customerId, CancellationToken cancellationToken) =>
            Task.FromResult(Travellers.Count(t => t.CustomerId == customerId));

        public void AddTraveller(SavedTraveller traveller) => Travellers.Add(traveller);

        public void RemoveTraveller(SavedTraveller traveller) => Travellers.Remove(traveller);

        public void Audit(AuditEntry entry) => _pendingAudit.Add(entry);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            AuditEntries.AddRange(_pendingAudit);
            _pendingAudit.Clear();
            return Task.FromResult(true);
        }
    }
}
