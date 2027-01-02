using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Customers.Domain;

internal enum ProfileError
{
    InvalidName,
    InvalidEmail,
    InvalidPhone,
}

/// <summary>
/// The signed-in customer's own contact details (ADR 0051, CUS-21): a display name for the greeting, and a contact email
/// and phone that later prefill a booking. Personal data, kept in the Customers schema only, keyed by our pseudonymous
/// customer id, until the customer erases it. Every field is optional; a profile with none is erased, not kept empty.
/// </summary>
internal sealed class CustomerProfile
{
    public const string DisplayNameField = "displayName";
    public const string ContactEmailField = "contactEmail";
    public const string ContactPhoneField = "contactPhone";

    private CustomerProfile()
    {
    }

    /// <summary>Our internal customer id: one profile per customer.</summary>
    public string CustomerId { get; private set; } = string.Empty;

    public string? DisplayName { get; private set; }

    public string? ContactEmail { get; private set; }

    public string? ContactPhone { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Result<CustomerProfile, ProfileError> For(string customerId, string? displayName, string? email, string? phone, DateTimeOffset at)
    {
        if (Check(displayName, email, phone) is { } error)
        {
            return Result<CustomerProfile, ProfileError>.Failure(error);
        }

        return Result<CustomerProfile, ProfileError>.Success(new CustomerProfile
        {
            CustomerId = customerId,
            DisplayName = displayName,
            ContactEmail = email,
            ContactPhone = phone,
            UpdatedAt = at,
        });
    }

    /// <summary>Replaces every field (null clears it).</summary>
    /// <returns>The names of the fields that changed (never their values), or why nothing was changed.</returns>
    public Result<IReadOnlyList<string>, ProfileError> Update(string? displayName, string? email, string? phone, DateTimeOffset at)
    {
        if (Check(displayName, email, phone) is { } error)
        {
            return Result<IReadOnlyList<string>, ProfileError>.Failure(error);
        }

        var changed = new List<string>();
        if (DisplayName != displayName)
        {
            changed.Add(DisplayNameField);
        }

        if (ContactEmail != email)
        {
            changed.Add(ContactEmailField);
        }

        if (ContactPhone != phone)
        {
            changed.Add(ContactPhoneField);
        }

        if (changed.Count > 0)
        {
            DisplayName = displayName;
            ContactEmail = email;
            ContactPhone = phone;
            UpdatedAt = at;
        }

        return Result<IReadOnlyList<string>, ProfileError>.Success(changed);
    }

    /// <summary>The names of the fields that hold a value (for the audit: never the values).</summary>
    public IReadOnlyList<string> FilledFields() =>
        [.. new[] { (DisplayNameField, DisplayName), (ContactEmailField, ContactEmail), (ContactPhoneField, ContactPhone) }
            .Where(f => f.Item2 is not null).Select(f => f.Item1)];

    /// <summary>Never the personal data: a generated or default ToString could print it into a log.</summary>
    public override string ToString() => "CustomerProfile";

    private static ProfileError? Check(string? displayName, string? email, string? phone) =>
        displayName is not null && !PersonalDataRules.IsDisplayName(displayName) ? ProfileError.InvalidName
        : email is not null && !PersonalDataRules.IsValidEmail(email) ? ProfileError.InvalidEmail
        : phone is not null && !PersonalDataRules.IsValidPhone(phone) ? ProfileError.InvalidPhone
        : null;
}

/// <summary>A saved traveller's details: the legal name as on the travel document, date of birth, gender. No document, ever.</summary>
internal sealed record SavedTravellerDetails(string GivenNames, string Surname, DateOnly DateOfBirth, TravellerGender Gender)
{
    public static readonly DateOnly EarliestDateOfBirth = new(1900, 1, 1);

    /// <summary>
    /// Names as airline systems take them (the order travellers' rule), a date of birth from 1900-01-01 and not in the
    /// future anywhere (the latest time zone is UTC+14), and a defined gender. The passenger type is not stored: it depends
    /// on each trip's dates and is checked when the traveller is given for an order.
    /// </summary>
    public bool IsValid(DateTimeOffset now) =>
        PersonalDataRules.IsLatinName(GivenNames) && PersonalDataRules.IsLatinName(Surname) && Enum.IsDefined(Gender)
        && DateOfBirth >= EarliestDateOfBirth && DateOfBirth <= DateOnly.FromDateTime(now.UtcDateTime.AddHours(14));

    public override string ToString() => "SavedTravellerDetails";
}

/// <summary>
/// A co-traveller the customer saved on their account (ADR 0051, CUS-22) to fill in later bookings, saved with the
/// customer's statement of consent (the wording version and when). Independent of the travellers given for orders: an
/// order keeps its own copy, so deleting a saved traveller never changes a booking. At most 9 per customer, checked by
/// the handler before a new one is added. Two parallel adds may both pass the check, so the customer's list is never
/// cut at the cap: every saved traveller stays visible and deletable on /account.
/// </summary>
internal sealed class SavedTraveller
{
    public const int MaxPerCustomer = 9;
    public const string GivenNamesField = "givenNames";
    public const string SurnameField = "surname";
    public const string DateOfBirthField = "dateOfBirth";
    public const string GenderField = "gender";

    private SavedTraveller()
    {
    }

    /// <summary>Chosen by the client (one per dialog), so a retried save updates rather than duplicates.</summary>
    public Guid Id { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    public string GivenNames { get; private set; } = string.Empty;

    public string Surname { get; private set; } = string.Empty;

    public DateOnly DateOfBirth { get; private set; }

    public TravellerGender Gender { get; private set; }

    /// <summary>The traveller the customer books for most, listed first; at most one (ADR 0062), set by the store in one statement.</summary>
    public bool IsDefault { get; private set; }

    /// <summary>The consent wording the customer confirmed for this traveller (ConsentWordings).</summary>
    public string ConsentWordingVersion { get; private set; } = string.Empty;

    public DateTimeOffset ConsentedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static SavedTraveller For(Guid id, string customerId, SavedTravellerDetails details, string consentWordingVersion, DateTimeOffset at) =>
        details.IsValid(at)
            ? new SavedTraveller
            {
                Id = id,
                CustomerId = customerId,
                GivenNames = details.GivenNames,
                Surname = details.Surname,
                DateOfBirth = details.DateOfBirth,
                Gender = details.Gender,
                ConsentWordingVersion = consentWordingVersion,
                ConsentedAt = at,
                CreatedAt = at,
                UpdatedAt = at,
            }
            : throw new ArgumentException("Saved traveller details must be valid.", nameof(details));

    /// <summary>Replaces the details and records the consent again (the customer confirmed it with this save).</summary>
    /// <returns>The names of the fields that changed, never their values.</returns>
    public IReadOnlyList<string> Update(SavedTravellerDetails details, string consentWordingVersion, DateTimeOffset at)
    {
        if (!details.IsValid(at))
        {
            throw new ArgumentException("Saved traveller details must be valid.", nameof(details));
        }

        var changed = new List<string>();
        if (GivenNames != details.GivenNames)
        {
            changed.Add(GivenNamesField);
        }

        if (Surname != details.Surname)
        {
            changed.Add(SurnameField);
        }

        if (DateOfBirth != details.DateOfBirth)
        {
            changed.Add(DateOfBirthField);
        }

        if (Gender != details.Gender)
        {
            changed.Add(GenderField);
        }

        GivenNames = details.GivenNames;
        Surname = details.Surname;
        DateOfBirth = details.DateOfBirth;
        Gender = details.Gender;
        ConsentWordingVersion = consentWordingVersion;
        ConsentedAt = at;
        UpdatedAt = at;
        return changed;
    }

    public override string ToString() => $"SavedTraveller {{ Id = {Id} }}";
}

/// <summary>The channels a marketing consent covers. Email only: no other marketing channel exists.</summary>
internal enum ConsentChannel
{
    Email,
}

/// <summary>
/// One marketing-consent decision (ADR 0051, CUS-29, R-4): opted in or out, against which wording, when. Append-only:
/// the history is the evidence, so a record is never changed or deleted (no setter is reachable, and the architecture
/// tests check it); the latest record per channel is the current state. Off until the first opt-in.
/// </summary>
internal sealed class MarketingConsentRecord
{
    private MarketingConsentRecord()
    {
    }

    public long Id { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    public ConsentChannel Channel { get; private set; }

    public bool OptedIn { get; private set; }

    /// <summary>The wording shown with the decision (ConsentWordings); a withdrawal is recorded against the current one.</summary>
    public string WordingVersion { get; private set; } = string.Empty;

    public DateTimeOffset RecordedAt { get; private set; }

    /// <summary>
    /// The record's place in the customer's history for its channel (1 for the first). Unique per customer and channel,
    /// so two parallel decisions read against the same latest record cannot both be appended: the second insert fails.
    /// </summary>
    public int Sequence { get; private set; }

    /// <summary>Records a decision that follows <paramref name="latest"/>, the latest record for this customer and channel (null before the first).</summary>
    public static MarketingConsentRecord Record(
        string customerId, ConsentChannel channel, bool optedIn, string wordingVersion, DateTimeOffset at, MarketingConsentRecord? latest) =>
        latest is not null && (latest.CustomerId != customerId || latest.Channel != channel)
            ? throw new ArgumentException("The latest record must be this customer's, for this channel.", nameof(latest))
            : new()
            {
                CustomerId = customerId,
                Channel = channel,
                OptedIn = optedIn,
                WordingVersion = wordingVersion,
                RecordedAt = at,
                Sequence = (latest?.Sequence ?? 0) + 1,
            };

    /// <summary>
    /// Whether a request changes nothing, so nothing is recorded: never opted in and not opting in, the same withdrawal
    /// again, or the same opt-in against the same wording.
    /// </summary>
    public static bool IsSameState(MarketingConsentRecord? latest, bool optIn, string wordingVersion) =>
        latest is null ? !optIn : latest.OptedIn == optIn && (!optIn || latest.WordingVersion == wordingVersion);
}
