using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.Application;

/// <summary>The account store (ADR 0051): profiles, saved travellers, marketing consents, in the Customers schema only.</summary>
internal interface ICustomerAccountStore
{
    /// <summary>The customer's profile, tracked; null when none is kept.</summary>
    Task<CustomerProfile?> FindProfileAsync(string customerId, CancellationToken cancellationToken);

    void AddProfile(CustomerProfile profile);

    void RemoveProfile(CustomerProfile profile);

    /// <summary>The latest consent record for the channel (the current state); null when never decided.</summary>
    Task<MarketingConsentRecord?> FindLatestConsentAsync(string customerId, ConsentChannel channel, CancellationToken cancellationToken);

    /// <summary>Appends a consent record. There is no way to change or remove one (append-only).</summary>
    void AddConsent(MarketingConsentRecord record);

    /// <summary>A saved traveller by id, whoever owns it (the caller checks the owner), tracked.</summary>
    Task<SavedTraveller?> FindTravellerAsync(Guid travellerId, CancellationToken cancellationToken);

    /// <summary>The customer's saved travellers, the default one first, then newest first, untracked.</summary>
    Task<IReadOnlyList<SavedTraveller>> ListTravellersAsync(string customerId, CancellationToken cancellationToken);

    Task<int> CountTravellersAsync(string customerId, CancellationToken cancellationToken);

    void AddTraveller(SavedTraveller traveller);

    void RemoveTraveller(SavedTraveller traveller);

    /// <summary>Adds an audit entry, saved atomically with the next <see cref="TrySaveAsync"/>.</summary>
    void Audit(AuditEntry entry);

    /// <summary>Saves; false (and nothing tracked any more) when another request changed or added the same row first.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

internal enum AccountFailure
{
    /// <summary>The display name is not acceptable.</summary>
    InvalidName,

    InvalidEmail,

    InvalidPhone,

    /// <summary>A saved traveller's name, date of birth or gender is not acceptable.</summary>
    InvalidDetails,

    /// <summary>No such saved traveller for this customer (another customer's is not found either).</summary>
    NotFound,

    /// <summary>The customer already has the most saved travellers allowed.</summary>
    LimitReached,

    /// <summary>The consent was given against a wording that is no longer current: nothing is recorded.</summary>
    WordingOutdated,

    /// <summary>An email opt-in needs a contact email on the profile.</summary>
    ContactEmailRequired,

    /// <summary>Another request changed the same data at the same time: try again.</summary>
    Conflict,
}

/// <summary>The profile as the customer sees it; every field empty when none is kept.</summary>
internal sealed record ProfileState(string? DisplayName, string? ContactEmail, string? ContactPhone, DateTimeOffset? UpdatedAt)
{
    public static readonly ProfileState Empty = new(null, null, null, null);

    public static ProfileState From(CustomerProfile? profile) =>
        profile is null ? Empty : new(profile.DisplayName, profile.ContactEmail, profile.ContactPhone, profile.UpdatedAt);

    public override string ToString() => "ProfileState";
}

internal sealed record SaveProfile(string CustomerId, string? DisplayName, string? ContactEmail, string? ContactPhone, AuditSource Source)
{
    public override string ToString() => "SaveProfile";
}

/// <summary>The current marketing consent for email: off until the first opt-in.</summary>
internal sealed record MarketingConsentState(bool OptedIn, string? WordingVersion, DateTimeOffset? ChangedAt)
{
    public static MarketingConsentState From(MarketingConsentRecord? latest) =>
        latest is null ? new(false, null, null) : new(latest.OptedIn, latest.WordingVersion, latest.RecordedAt);
}

internal sealed record SaveSavedTraveller(string CustomerId, Guid TravellerId, SavedTravellerDetails Details, string ConsentWordingVersion, AuditSource Source)
{
    public override string ToString() => $"SaveSavedTraveller {{ TravellerId = {TravellerId} }}";
}

internal sealed record SavedTravellerSaved(SavedTraveller Traveller, bool Created);

/// <summary>Audit wording shared by the account handlers: field names only, never values (ADR 0051).</summary>
internal static class AccountAudit
{
    public const string ProfileUpdated = "customer.profile.updated";
    public const string ProfileErased = "customer.profile.erased";
    public const string SavedTravellerSaved = "customer.saved-traveller.saved";
    public const string SavedTravellerDeleted = "customer.saved-traveller.deleted";

    public static string Actor(string customerId) => SaveOrderTravellersHandler.Actor(customerId);

    public static string ProfileTarget(string customerId) => $"customer:{customerId}";

    public static string TravellerTarget(Guid travellerId) => $"saved-traveller:{travellerId}";

    public static string? Fields(IReadOnlyList<string> fields) => fields.Count == 0 ? null : $"fields: {string.Join(", ", fields)}";

    public static readonly IReadOnlyList<string> TravellerFields =
        [SavedTraveller.GivenNamesField, SavedTraveller.SurnameField, SavedTraveller.DateOfBirthField, SavedTraveller.GenderField];
}

/// <summary>The customer's own profile (empty fields when none is kept).</summary>
internal sealed class CustomerProfileQuery(ICustomerAccountStore store)
{
    public async Task<ProfileState> GetAsync(string customerId, CancellationToken cancellationToken) =>
        ProfileState.From(await store.FindProfileAsync(customerId, cancellationToken));
}

/// <summary>
/// Saves the customer's profile (CUS-21): every field replaced, a null clears it, and all null erases the profile. Each
/// change is audited in the same save with the names of the fields changed, never their values. An unchanged profile
/// records nothing.
/// </summary>
internal sealed class SaveProfileHandler(ICustomerAccountStore store, EraseProfileHandler erase, TimeProvider timeProvider)
{
    public async Task<Result<ProfileState, AccountFailure>> HandleAsync(SaveProfile command, CancellationToken cancellationToken)
    {
        if (command is { DisplayName: null, ContactEmail: null, ContactPhone: null })
        {
            var erased = await erase.HandleAsync(command.CustomerId, command.Source, cancellationToken);
            return erased.IsSuccess ? Result<ProfileState, AccountFailure>.Success(ProfileState.Empty) : Failure(erased.Error);
        }

        var now = timeProvider.GetUtcNow();
        var profile = await store.FindProfileAsync(command.CustomerId, cancellationToken);
        IReadOnlyList<string> changed;
        if (profile is null)
        {
            var created = CustomerProfile.For(command.CustomerId, command.DisplayName, command.ContactEmail, command.ContactPhone, now);
            if (!created.IsSuccess)
            {
                return Failure(Map(created.Error));
            }

            profile = created.Value;
            store.AddProfile(profile);
            changed = profile.FilledFields();
        }
        else
        {
            var updated = profile.Update(command.DisplayName, command.ContactEmail, command.ContactPhone, now);
            if (!updated.IsSuccess)
            {
                return Failure(Map(updated.Error));
            }

            changed = updated.Value;
            if (changed.Count == 0)
            {
                return Result<ProfileState, AccountFailure>.Success(ProfileState.From(profile));
            }
        }

        store.Audit(AuditEntry.For(command.Source, now, AccountAudit.Actor(command.CustomerId), AccountAudit.ProfileUpdated,
            AccountAudit.ProfileTarget(command.CustomerId), null, AccountAudit.Fields(changed)));
        return await store.TrySaveAsync(cancellationToken)
            ? Result<ProfileState, AccountFailure>.Success(ProfileState.From(profile))
            : Failure(AccountFailure.Conflict);
    }

    private static AccountFailure Map(ProfileError error) => error switch
    {
        ProfileError.InvalidName => AccountFailure.InvalidName,
        ProfileError.InvalidEmail => AccountFailure.InvalidEmail,
        _ => AccountFailure.InvalidPhone,
    };

    private static Result<ProfileState, AccountFailure> Failure(AccountFailure failure) => Result<ProfileState, AccountFailure>.Failure(failure);
}

/// <summary>Erases the customer's profile: idempotent (nothing kept is success), audited with the field names it held.</summary>
internal sealed class EraseProfileHandler(ICustomerAccountStore store, TimeProvider timeProvider)
{
    public async Task<Result<bool, AccountFailure>> HandleAsync(string customerId, AuditSource source, CancellationToken cancellationToken)
    {
        if (await store.FindProfileAsync(customerId, cancellationToken) is not { } profile)
        {
            return Result<bool, AccountFailure>.Success(false);
        }

        store.RemoveProfile(profile);
        store.Audit(AuditEntry.For(source, timeProvider.GetUtcNow(), AccountAudit.Actor(customerId), AccountAudit.ProfileErased,
            AccountAudit.ProfileTarget(customerId), AccountAudit.Fields(profile.FilledFields()), null));
        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<bool, AccountFailure>.Success(true);
        }

        // A parallel erase removed it first: the outcome asked for holds. A parallel change is a conflict.
        return await store.FindProfileAsync(customerId, cancellationToken) is null
            ? Result<bool, AccountFailure>.Success(false)
            : Result<bool, AccountFailure>.Failure(AccountFailure.Conflict);
    }
}

/// <summary>The customer's email marketing consent, with the current wording to show.</summary>
internal sealed class MarketingConsentQuery(ICustomerAccountStore store)
{
    public async Task<MarketingConsentState> GetAsync(string customerId, CancellationToken cancellationToken) =>
        MarketingConsentState.From(await store.FindLatestConsentAsync(customerId, ConsentChannel.Email, cancellationToken));
}

/// <summary>
/// Records an email marketing decision (CUS-29, R-4), append-only. An opt-in must name the current wording (otherwise
/// <see cref="AccountFailure.WordingOutdated"/>, nothing recorded) and needs a contact email on the profile. Withdrawal
/// is always accepted, against the current wording. A request that changes nothing records nothing.
/// </summary>
internal sealed class SetMarketingConsentHandler(ICustomerAccountStore store, TimeProvider timeProvider)
{
    public async Task<Result<MarketingConsentState, AccountFailure>> HandleAsync(
        string customerId, bool optIn, string wordingVersion, CancellationToken cancellationToken)
    {
        var current = ConsentWordings.MarketingEmail.Version;
        if (optIn && wordingVersion != current)
        {
            return Failure(AccountFailure.WordingOutdated);
        }

        var latest = await store.FindLatestConsentAsync(customerId, ConsentChannel.Email, cancellationToken);
        if (MarketingConsentRecord.IsSameState(latest, optIn, current))
        {
            return Result<MarketingConsentState, AccountFailure>.Success(MarketingConsentState.From(latest));
        }

        if (optIn && await store.FindProfileAsync(customerId, cancellationToken) is not { ContactEmail: not null })
        {
            return Failure(AccountFailure.ContactEmailRequired);
        }

        var record = MarketingConsentRecord.Record(customerId, ConsentChannel.Email, optIn, current, timeProvider.GetUtcNow(), latest);
        store.AddConsent(record);
        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<MarketingConsentState, AccountFailure>.Success(MarketingConsentState.From(record));
        }

        // A parallel decision took this sequence number first (unique per customer and channel). If it asked for the
        // same state, the outcome holds and nothing more is recorded; a different decision is a conflict.
        var winner = await store.FindLatestConsentAsync(customerId, ConsentChannel.Email, cancellationToken);
        return MarketingConsentRecord.IsSameState(winner, optIn, current)
            ? Result<MarketingConsentState, AccountFailure>.Success(MarketingConsentState.From(winner))
            : Failure(AccountFailure.Conflict);
    }

    private static Result<MarketingConsentState, AccountFailure> Failure(AccountFailure failure) =>
        Result<MarketingConsentState, AccountFailure>.Failure(failure);
}

/// <summary>The customer's saved travellers, newest first.</summary>
internal sealed class SavedTravellersQuery(ICustomerAccountStore store)
{
    public Task<IReadOnlyList<SavedTraveller>> ListAsync(string customerId, CancellationToken cancellationToken) =>
        store.ListTravellersAsync(customerId, cancellationToken);
}

/// <summary>
/// Saves a co-traveller (CUS-22) by the client's id: created (at most 9 per customer) or updated, each time with the
/// customer's consent against the current wording. Another customer's id is not found and never overwritten. A
/// parallel save of the same id is applied once more as an update, so one row results.
/// </summary>
internal sealed class SaveSavedTravellerHandler(ICustomerAccountStore store, TimeProvider timeProvider)
{
    public async Task<Result<SavedTravellerSaved, AccountFailure>> HandleAsync(SaveSavedTraveller command, CancellationToken cancellationToken)
    {
        if (command.ConsentWordingVersion != ConsentWordings.SavedTraveller.Version)
        {
            return Failure(AccountFailure.WordingOutdated);
        }

        if (!command.Details.IsValid(timeProvider.GetUtcNow()))
        {
            return Failure(AccountFailure.InvalidDetails);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var now = timeProvider.GetUtcNow();
            var traveller = await store.FindTravellerAsync(command.TravellerId, cancellationToken);
            bool created;
            IReadOnlyList<string> changed;
            if (traveller is not null)
            {
                if (traveller.CustomerId != command.CustomerId)
                {
                    return Failure(AccountFailure.NotFound);
                }

                changed = traveller.Update(command.Details, command.ConsentWordingVersion, now);
                created = false;
            }
            else
            {
                if (await store.CountTravellersAsync(command.CustomerId, cancellationToken) >= SavedTraveller.MaxPerCustomer)
                {
                    return Failure(AccountFailure.LimitReached);
                }

                traveller = SavedTraveller.For(command.TravellerId, command.CustomerId, command.Details, command.ConsentWordingVersion, now);
                store.AddTraveller(traveller);
                changed = AccountAudit.TravellerFields;
                created = true;
            }

            var after = AccountAudit.Fields(changed) is { } fields ? $"{fields}; consent: {command.ConsentWordingVersion}" : $"consent: {command.ConsentWordingVersion}";
            store.Audit(AuditEntry.For(command.Source, now, AccountAudit.Actor(command.CustomerId), AccountAudit.SavedTravellerSaved,
                AccountAudit.TravellerTarget(command.TravellerId), null, after));
            if (await store.TrySaveAsync(cancellationToken))
            {
                return Result<SavedTravellerSaved, AccountFailure>.Success(new SavedTravellerSaved(traveller, created));
            }
        }

        return Failure(AccountFailure.Conflict);
    }

    private static Result<SavedTravellerSaved, AccountFailure> Failure(AccountFailure failure) =>
        Result<SavedTravellerSaved, AccountFailure>.Failure(failure);
}

/// <summary>Deletes a saved traveller for good (hard delete), audited. Orders keep their own copies, untouched.</summary>
internal sealed class DeleteSavedTravellerHandler(ICustomerAccountStore store, TimeProvider timeProvider)
{
    public async Task<Result<bool, AccountFailure>> HandleAsync(string customerId, Guid travellerId, AuditSource source, CancellationToken cancellationToken)
    {
        if (await store.FindTravellerAsync(travellerId, cancellationToken) is not { } traveller || traveller.CustomerId != customerId)
        {
            return Result<bool, AccountFailure>.Failure(AccountFailure.NotFound);
        }

        store.RemoveTraveller(traveller);
        store.Audit(AuditEntry.For(source, timeProvider.GetUtcNow(), AccountAudit.Actor(customerId), AccountAudit.SavedTravellerDeleted,
            AccountAudit.TravellerTarget(travellerId), AccountAudit.Fields(AccountAudit.TravellerFields), null));
        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<bool, AccountFailure>.Success(true);
        }

        // Deleted by a parallel request (now not found), or changed meanwhile (try again).
        return Result<bool, AccountFailure>.Failure(
            await store.FindTravellerAsync(travellerId, cancellationToken) is null ? AccountFailure.NotFound : AccountFailure.Conflict);
    }
}
