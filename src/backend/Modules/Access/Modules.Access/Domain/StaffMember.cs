using System.Text;
using System.Text.RegularExpressions;
using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Access.Domain;

/// <summary>
/// A staff member, identified by a workforce identity-provider account (ADR 0008): the token's issuer and the user's
/// object id (Entra <c>oid</c>) map to one internal <see cref="Id"/>, which is the only staff id timelines, audit entries
/// and logs ever carry. The directory (BO-1) also keeps the display name and email the identity provider gives at sign-in
/// (PII: shown to staff only, never logged, audited, put in an event or a timeline) and the Amadeus sign an
/// Administrator sets (Internal). Reference data: no state machine and no timeline.
/// </summary>
internal sealed partial class StaffMember
{
    public const int MaxIssuerLength = 256;
    public const int MaxObjectIdLength = 128;
    public const int MaxDisplayNameLength = 200;
    public const int MaxEmailLength = 254;
    public const int MaxAmadeusSignLength = 8;

    private StaffMember()
    {
    }

    public Guid Id { get; private set; }

    public string IdentityIssuer { get; private set; } = string.Empty;

    public string IdentityObjectId { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>PII: the identity provider's display name, as last seen at sign-in.</summary>
    public string? DisplayName { get; private set; }

    /// <summary>PII: the identity provider's email, as last seen at sign-in (lower-case).</summary>
    public string? Email { get; private set; }

    /// <summary>Internal: the staff member's Amadeus sign (2 to 8 letters or digits), unique among staff.</summary>
    public string? AmadeusSign { get; private set; }

    /// <summary>When the name or email last changed.</summary>
    public DateTimeOffset? ProfileUpdatedAt { get; private set; }

    /// <summary>The id other modules see (timelines, audit): the internal id without dashes.</summary>
    public string StaffId => Id.ToString("N");

    // Printable ASCII without spaces, compared exactly: two accounts never collapse into one staff member.
    public static bool IsValidIdentity(string? issuer, string? objectId) =>
        issuer is { Length: > 0 and <= MaxIssuerLength } && objectId is { Length: > 0 and <= MaxObjectIdLength }
        && issuer.All(c => c is > ' ' and <= '~') && objectId.All(c => c is > ' ' and <= '~');

    public static StaffMember For(string issuer, string objectId, DateTimeOffset at) =>
        IsValidIdentity(issuer, objectId)
            ? new StaffMember { Id = Guid.NewGuid(), IdentityIssuer = issuer, IdentityObjectId = objectId, CreatedAt = at }
            : throw new ArgumentException("An identity issuer and object id are required.");

    /// <summary>
    /// Records the name and email the identity provider gave at sign-in. A missing (or invalid) claim keeps the stored
    /// value. False when nothing changed, so a sign-in writes only on a change.
    /// </summary>
    public bool UpdateProfile(StaffProfile profile, DateTimeOffset at)
    {
        var name = CleanName(profile.DisplayName) ?? DisplayName;
        var email = CleanEmail(profile.Email) ?? Email;
        if (string.Equals(name, DisplayName, StringComparison.Ordinal) && string.Equals(email, Email, StringComparison.Ordinal))
        {
            return false;
        }

        DisplayName = name;
        Email = email;
        ProfileUpdatedAt = at;
        return true;
    }

    /// <summary>Sets (or, with null, clears) the Amadeus sign: trimmed and upper-cased. False when it is already this sign.</summary>
    public Result<bool, StaffDirectoryFailure> SetAmadeusSign(string? sign)
    {
        var normalized = sign?.Trim().ToUpperInvariant();
        if (normalized is { Length: 0 })
        {
            normalized = null;
        }

        if (normalized is not null && !AmadeusSignPattern().IsMatch(normalized))
        {
            return Result<bool, StaffDirectoryFailure>.Failure(StaffDirectoryFailure.Invalid);
        }

        if (string.Equals(normalized, AmadeusSign, StringComparison.Ordinal))
        {
            return Result<bool, StaffDirectoryFailure>.Success(false);
        }

        AmadeusSign = normalized;
        return Result<bool, StaffDirectoryFailure>.Success(true);
    }

    // Trimmed, without control characters, clipped; null when nothing is left.
    private static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Where(c => !char.IsControl(c)))
        {
            builder.Append(c);
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length > MaxDisplayNameLength)
        {
            cleaned = cleaned[..MaxDisplayNameLength].TrimEnd();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }

    // Trimmed and lower-cased, exactly one '@' with something on both sides, no spaces or control characters.
    private static string? CleanEmail(string? email)
    {
        var cleaned = email?.Trim().ToLowerInvariant();
        if (cleaned is not { Length: > 2 and <= MaxEmailLength } || cleaned.Count(c => c == '@') != 1
            || cleaned[0] == '@' || cleaned[^1] == '@' || cleaned.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return null;
        }

        return cleaned;
    }

    [GeneratedRegex("^[A-Z0-9]{2,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex AmadeusSignPattern();
}

/// <summary>
/// The name and email claims of a sign-in (PII): never printed, logged or audited. Either may be missing.
/// </summary>
internal sealed record StaffProfile(string? DisplayName, string? Email)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Profile = redacted");
        return true;
    }
}

internal enum StaffDirectoryFailure
{
    NotFound,

    /// <summary>Not a valid sign (2 to 8 letters or digits), or no valid reason.</summary>
    Invalid,

    /// <summary>Another staff member holds this sign.</summary>
    SignTaken,

    /// <summary>Changed at the same time: nothing was saved; try again.</summary>
    Conflict,
}
