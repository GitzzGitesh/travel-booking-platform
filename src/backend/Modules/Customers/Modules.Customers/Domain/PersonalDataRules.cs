using System.Globalization;
using System.Net.Mail;

namespace TravelBooking.Modules.Customers.Domain;

/// <summary>
/// The rules every piece of customer personal data follows (order travellers and contacts, the account profile, saved
/// travellers): one place, so a value accepted on the account is accepted at booking too.
/// </summary>
internal static class PersonalDataRules
{
    public const int MaxNameLength = 60;
    public const int MaxEmailLength = 254;
    public const int MaxPhoneLength = 16;
    public const int MaxFrequentFlyerNumberLength = 20;
    public const int MaxTaxIdLength = 30;

    /// <summary>
    /// A legal name as airline systems take it: Latin letters, with spaces, hyphens and apostrophes, no leading or
    /// trailing space.
    /// </summary>
    public static bool IsLatinName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && name.Trim() == name
        && name.All(c => char.IsAsciiLetter(c) || c is ' ' or '-' or '\'') && name.Any(char.IsAsciiLetter);

    /// <summary>
    /// A display name (the account's greeting only, never sent to a supplier): any script, but no control or format
    /// characters (which could disguise the text), no leading or trailing space, at most 60 characters.
    /// </summary>
    public static bool IsDisplayName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && name.Trim() == name
        && name.All(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not UnicodeCategory.Format)
        && name.Any(char.IsLetter);

    public static bool IsValidEmail(string? email) =>
        email is { Length: > 0 and <= MaxEmailLength } && !email.Any(char.IsWhiteSpace)
        && MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;

    /// <summary>An IATA airline code and a membership number of letters and digits, as airlines print it.</summary>
    public static bool IsFrequentFlyer(string airline, string number) =>
        airline is { Length: 2 } && airline.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) && airline.Any(char.IsAsciiLetter)
        && number is { Length: >= 4 and <= MaxFrequentFlyerNumberLength } && number.All(char.IsAsciiLetterOrDigit);

    /// <summary>A line printed on an invoice: any script, but no control or format characters, no leading or trailing space.</summary>
    public static bool IsPrintableLine(string? text, int maxLength) =>
        text is { Length: > 0 } && text.Length <= maxLength && text.Trim() == text
        && text.All(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not UnicodeCategory.Format);

    /// <summary>A tax registration number (GST, VAT, matricule fiscale): every country has its own form, so only the characters are checked.</summary>
    public static bool IsTaxId(string? taxId) =>
        taxId is { Length: >= 5 and <= MaxTaxIdLength } && taxId.Trim() == taxId
        && taxId.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '.' or ' ') && taxId.Any(char.IsAsciiDigit);

    /// <summary>E.164: a plus sign and 7 to 15 digits.</summary>
    public static bool IsValidPhone(string? phone) =>
        phone is { Length: >= 8 and <= MaxPhoneLength } && phone[0] == '+' && phone[1] is >= '1' and <= '9' && phone[1..].All(char.IsAsciiDigit);
}
