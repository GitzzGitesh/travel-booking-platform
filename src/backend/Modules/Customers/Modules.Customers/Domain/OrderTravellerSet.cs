using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Customers.Domain;

internal enum PassengerKind
{
    Adult,
    Child,
    Infant,
}

/// <summary>As airlines take it. Other values follow when suppliers accept them.</summary>
internal enum TravellerGender
{
    Female,
    Male,
}

internal enum TravellerSetError
{
    /// <summary>The travellers do not match the order's passenger mix.</summary>
    WrongPassengers,

    /// <summary>A name, date of birth, gender or contact detail is not acceptable.</summary>
    InvalidDetails,

    /// <summary>Under a legal hold, or already anonymised: personal data is not changed.</summary>
    Frozen,
}

/// <summary>
/// The personal data an order needs (Q9, ADR 0020): the booker's contact and one traveller per passenger (legal name as
/// on the travel document, date of birth, gender), kept only in the Customers schema, keyed by our internal ids. Nothing
/// else is asked for, and two things are taken only when the customer chooses to give them (ADR 0057): a traveller's
/// frequent-flyer number, and the company to invoice. Never meal or medical requests. It is anonymised after its
/// retention date (the last travel date plus the retention period) unless a legal hold stops it; the order and financial
/// records elsewhere only ever hold the internal ids.
/// </summary>
internal sealed class OrderTravellerSet
{
    public const int MaxNameLength = PersonalDataRules.MaxNameLength;
    public const int MaxEmailLength = PersonalDataRules.MaxEmailLength;

    private readonly List<Traveller> _travellers = [];

    private OrderTravellerSet()
    {
    }

    /// <summary>The Orders order these travellers belong to (an id only: no foreign key across schemas).</summary>
    public Guid OrderId { get; private set; }

    /// <summary>Our internal customer id, the order's owner.</summary>
    public string CustomerId { get; private set; } = string.Empty;

    public string? ContactEmail { get; private set; }

    public string? ContactPhone { get; private set; }

    /// <summary>The company to name on the receipt, only when the customer asked for it (ADR 0057).</summary>
    public InvoiceDetails? Invoice => InvoiceCompany is { } company && InvoiceTaxId is { } taxId && InvoiceAddress is { } address
        ? new InvoiceDetails(company, taxId, address, InvoiceRegion)
        : null;

    private string? InvoiceCompany { get; set; }

    private string? InvoiceTaxId { get; set; }

    private string? InvoiceAddress { get; set; }

    private string? InvoiceRegion { get; set; }

    public IReadOnlyList<Traveller> Travellers => _travellers;

    /// <summary>The last travel date: every retention date counts from it.</summary>
    public DateOnly LastTravelDate { get; private set; }

    /// <summary>After this date the travellers' and booker's personal data is anonymised (unless on legal hold).</summary>
    public DateOnly RetainUntil { get; private set; }

    /// <summary>After this date the travel documents are crypto-shredded (unless on legal hold).</summary>
    public DateOnly DocumentsRetainUntil { get; private set; }

    public DateTimeOffset? AnonymisedAt { get; private set; }

    /// <summary>A legal hold (dispute, chargeback, fraud or legal case) suspends anonymisation and shredding.</summary>
    public bool LegalHold { get; private set; }

    /// <summary>
    /// After an approved release (ADR 0026), the purge waits until after this date: a mistaken release can be undone by placing
    /// the hold again meanwhile. Null when no release is in its grace period.
    /// </summary>
    public DateOnly? PurgeNotBefore { get; private set; }

    /// <summary>Whether retention may be applied today: not held, and past any grace period after a release.</summary>
    public bool MayPurge(DateOnly today) => !LegalHold && (PurgeNotBefore is null || PurgeNotBefore < today);

    public DateTimeOffset UpdatedAt { get; private set; }

    public int Revision { get; private set; }

    public bool IsFrozen => LegalHold || AnonymisedAt is not null;

    public static OrderTravellerSet Start(Guid orderId, string customerId, DateTimeOffset at) =>
        new() { OrderId = orderId, CustomerId = customerId, UpdatedAt = at };

    /// <summary>
    /// Replaces the contact and travellers. A traveller whose name, date of birth or gender is unchanged keeps their
    /// document; any other document is dropped (it would no longer match the traveller) and must be given again.
    /// </summary>
    /// <returns>The documents to shred, or an error.</returns>
    public Result<IReadOnlyList<Guid>, TravellerSetError> Replace(
        string email, string phone, IReadOnlyList<TravellerDetails> travellers, PassengerCounts expected, RetentionDates retention, DateTimeOffset at,
        InvoiceDetails? invoice = null)
    {
        if (IsFrozen)
        {
            return Result<IReadOnlyList<Guid>, TravellerSetError>.Failure(TravellerSetError.Frozen);
        }

        if (travellers.Count(t => t.Kind == PassengerKind.Adult) != expected.Adults
            || travellers.Count(t => t.Kind == PassengerKind.Child) != expected.Children
            || travellers.Count(t => t.Kind == PassengerKind.Infant) != expected.Infants)
        {
            return Result<IReadOnlyList<Guid>, TravellerSetError>.Failure(TravellerSetError.WrongPassengers);
        }

        if (!PersonalDataRules.IsValidEmail(email) || !PersonalDataRules.IsValidPhone(phone) || travellers.Any(t => !t.IsValid(retention.LastTravelDate))
            || invoice is { IsValid: false })
        {
            return Result<IReadOnlyList<Guid>, TravellerSetError>.Failure(TravellerSetError.InvalidDetails);
        }

        var dropped = new List<Guid>();
        var next = new List<Traveller>();
        for (var position = 0; position < travellers.Count; position++)
        {
            var details = travellers[position];
            var existing = _travellers.SingleOrDefault(t => t.Position == position);
            if (existing is not null && existing.Details == details with { FrequentFlyer = existing.FrequentFlyer })
            {
                existing.FrequentFlyer = details.FrequentFlyer; // not part of who they are: their document still matches
                next.Add(existing);
                continue;
            }

            if (existing?.DocumentId is { } document)
            {
                dropped.Add(document);
            }

            next.Add(new Traveller(Guid.NewGuid(), position, details));
        }

        dropped.AddRange(_travellers.Where(t => t.Position >= travellers.Count && t.DocumentId is not null).Select(t => t.DocumentId!.Value));
        _travellers.Clear();
        _travellers.AddRange(next);
        ContactEmail = email;
        ContactPhone = phone;
        SetInvoice(invoice);
        ApplyRetention(retention);
        Touch(at);
        return Result<IReadOnlyList<Guid>, TravellerSetError>.Success(dropped);
    }

    /// <summary>Links a stored document to the traveller at <paramref name="position"/>; <paramref name="replaced"/> is the document it replaces, if any.</summary>
    /// <returns>Null when attached; otherwise why not.</returns>
    public TravellerSetError? AttachDocument(int position, Guid documentId, DateTimeOffset at, out Guid? replaced)
    {
        replaced = null;
        if (IsFrozen || _travellers.SingleOrDefault(t => t.Position == position) is not { } traveller)
        {
            return IsFrozen ? TravellerSetError.Frozen : TravellerSetError.WrongPassengers;
        }

        replaced = traveller.DocumentId;
        traveller.DocumentId = documentId;
        Touch(at);
        return null;
    }

    /// <summary>The travel dates can move (a new offer at revalidation); retention follows the latest.</summary>
    public void ApplyRetention(RetentionDates retention)
    {
        LastTravelDate = retention.LastTravelDate;
        RetainUntil = retention.PersonalDataUntil;
        DocumentsRetainUntil = retention.DocumentsUntil;
    }

    /// <summary>
    /// The order was abandoned before booking, with no payment unsettled (Q9, approved 2026-09-29): its documents are due
    /// at once (the retention dates are the last day kept), and the rest of the personal data after a grace period. Only
    /// ever shortens retention. A legal hold still blocks the purge. Returns whether anything changed.
    /// </summary>
    public bool OrderAbandoned(DateOnly abandonedOn, int graceDays, DateTimeOffset at)
    {
        var documentsUntil = abandonedOn.AddDays(-1);
        var personalDataUntil = abandonedOn.AddDays(graceDays);
        if (DocumentsRetainUntil <= documentsUntil && RetainUntil <= personalDataUntil)
        {
            return false;
        }

        DocumentsRetainUntil = DocumentsRetainUntil < documentsUntil ? DocumentsRetainUntil : documentsUntil;
        RetainUntil = RetainUntil < personalDataUntil ? RetainUntil : personalDataUntil;
        Touch(at);
        return true;
    }

    public void PlaceLegalHold(DateTimeOffset at)
    {
        LegalHold = true;
        PurgeNotBefore = null; // held again: the grace period of an earlier release no longer matters
        Touch(at);
    }

    /// <summary>Releases an approved hold (ADR 0026): the purge may apply retention only after the grace period.</summary>
    public void ReleaseLegalHold(DateTimeOffset at, int graceDays)
    {
        LegalHold = false;
        PurgeNotBefore = DateOnly.FromDateTime(at.UtcDateTime).AddDays(graceDays);
        Touch(at);
    }

    /// <summary>
    /// Removes the personal data for good: names, dates of birth, genders and the contact. The travellers keep their
    /// passenger type and position, so booking and financial records still add up. Returns the documents to shred.
    /// </summary>
    public IReadOnlyList<Guid> Anonymise(DateTimeOffset at)
    {
        var documents = _travellers.Where(t => t.DocumentId is not null).Select(t => t.DocumentId!.Value).ToList();
        foreach (var traveller in _travellers)
        {
            traveller.Anonymise();
        }

        ContactEmail = null;
        ContactPhone = null;
        SetInvoice(null);
        AnonymisedAt = at;
        Touch(at);
        return documents;
    }

    /// <summary>
    /// Records that the travellers' documents were shredded (retention): they are no longer provided. Changes the set, so
    /// its row version guards the purge against a legal hold placed meanwhile.
    /// </summary>
    public void DocumentsShredded(DateTimeOffset at)
    {
        foreach (var traveller in _travellers)
        {
            traveller.DocumentId = null;
        }

        Touch(at);
    }

    private void SetInvoice(InvoiceDetails? invoice) =>
        (InvoiceCompany, InvoiceTaxId, InvoiceAddress, InvoiceRegion) = (invoice?.CompanyName, invoice?.TaxId, invoice?.Address, invoice?.Region);

    private void Touch(DateTimeOffset at)
    {
        UpdatedAt = at;
        Revision++;
    }
}

/// <summary>One traveller: their position in the order, and their details until anonymised.</summary>
internal sealed class Traveller
{
    private Traveller()
    {
    }

    public Traveller(Guid id, int position, TravellerDetails details)
    {
        Id = id;
        Position = position;
        Kind = details.Kind;
        GivenNames = details.GivenNames;
        Surname = details.Surname;
        DateOfBirth = details.DateOfBirth;
        Gender = details.Gender;
        FrequentFlyer = details.FrequentFlyer;
    }

    public Guid Id { get; private set; }

    public int Position { get; private set; }

    public PassengerKind Kind { get; private set; }

    public string? GivenNames { get; private set; }

    public string? Surname { get; private set; }

    public DateOnly? DateOfBirth { get; private set; }

    public TravellerGender? Gender { get; private set; }

    public FrequentFlyer? FrequentFlyer
    {
        get => FrequentFlyerAirline is { } airline && FrequentFlyerNumber is { } number ? new FrequentFlyer(airline, number) : null;
        internal set => (FrequentFlyerAirline, FrequentFlyerNumber) = (value?.Airline, value?.Number);
    }

    private string? FrequentFlyerAirline { get; set; }

    private string? FrequentFlyerNumber { get; set; }

    /// <summary>The stored travel document, when the supplier requires one.</summary>
    public Guid? DocumentId { get; internal set; }

    public TravellerDetails? Details => GivenNames is not null && Surname is not null && DateOfBirth is { } born && Gender is { } gender
        ? new TravellerDetails(Kind, GivenNames, Surname, born, gender) { FrequentFlyer = FrequentFlyer }
        : null;

    internal void Anonymise()
    {
        GivenNames = null;
        Surname = null;
        DateOfBirth = null;
        Gender = null;
        FrequentFlyer = null;
        DocumentId = null;
    }
}

/// <summary>An airline's loyalty membership, given by choice (ADR 0057). Personal data: never printed.</summary>
/// <param name="Airline">The programme's airline, its two-character IATA code.</param>
internal sealed record FrequentFlyer(string Airline, string Number)
{
    public override string ToString() => $"FrequentFlyer {{ Airline = {Airline} }}";

    public bool IsValid => PersonalDataRules.IsFrequentFlyer(Airline, Number);
}

/// <summary>Who to name on the receipt besides the travellers, given by choice (ADR 0057). Never printed in a log.</summary>
/// <param name="TaxId">The company's tax registration number (GST, VAT, matricule fiscale), as it gives it.</param>
/// <param name="Region">The state or region, where the tax office needs one.</param>
internal sealed record InvoiceDetails(string CompanyName, string TaxId, string Address, string? Region)
{
    public const int MaxCompanyLength = 120;
    public const int MaxAddressLength = 200;
    public const int MaxRegionLength = 60;

    public override string ToString() => "InvoiceDetails";

    public bool IsValid => PersonalDataRules.IsPrintableLine(CompanyName, MaxCompanyLength) && PersonalDataRules.IsTaxId(TaxId)
        && PersonalDataRules.IsPrintableLine(Address, MaxAddressLength) && (Region is null || PersonalDataRules.IsPrintableLine(Region, MaxRegionLength));
}

/// <summary>A traveller's details as airlines need them: the legal name as on the travel document, date of birth, gender.</summary>
internal sealed record TravellerDetails(PassengerKind Kind, string GivenNames, string Surname, DateOnly DateOfBirth, TravellerGender Gender)
{
    public FrequentFlyer? FrequentFlyer { get; init; }

    /// <summary>Never the personal data: a record's generated ToString would print it into any log or exception.</summary>
    public override string ToString() => $"TravellerDetails {{ Kind = {Kind} }}";

    /// <summary>
    /// Names in Latin letters (with spaces, hyphens and apostrophes), as airline systems take them. The age must fit the
    /// passenger type on the last travel date (IATA: infants under 2, children 2 to 11, adults 12 and over); the supplier
    /// makes the final check.
    /// </summary>
    public bool IsValid(DateOnly lastTravelDate)
    {
        if (!PersonalDataRules.IsLatinName(GivenNames) || !PersonalDataRules.IsLatinName(Surname) || !Enum.IsDefined(Kind) || !Enum.IsDefined(Gender)
            || DateOfBirth.Year < 1900 || DateOfBirth > lastTravelDate || FrequentFlyer is { IsValid: false })
        {
            return false;
        }

        var age = lastTravelDate.Year - DateOfBirth.Year;
        if (DateOfBirth.AddYears(age) > lastTravelDate)
        {
            age--;
        }
        return Kind switch
        {
            PassengerKind.Infant => age < 2,
            PassengerKind.Child => age is >= 2 and < 12,
            _ => age >= 12,
        };
    }
}

/// <summary>The passenger mix travellers are given for.</summary>
internal sealed record PassengerCounts(int Adults, int Children, int Infants);

/// <summary>When an order's personal data and documents are removed (Q9: counted from the last travel date).</summary>
internal sealed record RetentionDates(DateOnly LastTravelDate, DateOnly PersonalDataUntil, DateOnly DocumentsUntil);
