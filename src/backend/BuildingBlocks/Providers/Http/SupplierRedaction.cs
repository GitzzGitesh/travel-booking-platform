using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TravelBooking.BuildingBlocks.Providers.Http;

/// <summary>
/// Supplier free text after redaction (FLT-07, ADR 0040): the only type a supplier adapter's log method takes for text it
/// did not write itself. Made only by <see cref="SupplierRedaction"/>, so raw supplier text cannot reach a log by accident.
/// </summary>
public readonly record struct RedactedText
{
    private readonly string? _value;

    private RedactedText(string value) => _value = value;

    public string Value => _value ?? string.Empty;

    public override string ToString() => Value;

    internal static RedactedText Of(string value) => new(value);
}

/// <summary>
/// The redaction layer for supplier traffic (security rules: supplier request/response capture goes through it; FLT-07,
/// ADR 0040). Every value under a personal-data or card key is replaced, and e-mail addresses, card-like digit runs,
/// phone numbers and dates left in any other text are masked. Deny-list based, so codes and ids survive for operators.
/// </summary>
public static partial class SupplierRedaction
{
    public const int DefaultMaxLength = 500;
    public const int MaxCodeLength = 200;
    private const string _redacted = "[redacted]";

    // Compared without case, '_' or '-' (first_name, firstName and first-name are one key). Objects under these keys are
    // replaced whole (a document's or phone's "number" with them).
    private static readonly HashSet<string> _deniedKeys = new(StringComparer.Ordinal)
    {
        "name", "firstname", "lastname", "givenname", "givennames", "familyname", "surname", "middlename", "fullname", "title", "gender",
        "email", "emails", "emailaddress", "phone", "phones", "phonenumber", "mobile", "contact", "contacts",
        "dateofbirth", "birthdate", "bornon", "dob", "document", "documents", "documentnumber", "identitydocuments", "passport", "nationality",
        "address", "addresslines", "line1", "line2", "street", "postalcode", "zip", "city",
        "holder", "cardholder", "card", "cardnumber", "cvc", "cvv", "pan", "expmonth", "expyear", "billingdetails",
        "travelers", "travellers", "passengers", "guests", "docnumber", "docno", "docid",
    };

    // Compound keys (passengerName, contact_phone, billingAddress, dateOfBirthUtc) are denied when their normalised name
    // contains one of these stems. Over-redaction is accepted in logs.
    private static readonly string[] _sensitiveStems =
    [
        "name", "email", "phone", "mobile", "birth", "passport", "document", "address", "street", "postal",
        "card", "holder", "nationality", "gender", "contact",
    ];

    // Short stems match only as the whole key or its end (cardPan, travelerDob, homeZip), so expand, company and
    // occupancy keep their values.
    private static readonly string[] _sensitiveSuffixes = ["dob", "zip", "cvc", "cvv", "pan"];

    // Ids and codes a stem would catch, kept readable for operators. Card brand is allowed by the security rules.
    private static readonly HashSet<string> _allowedKeys = new(StringComparer.Ordinal)
    {
        "documenttype", "cardbrand", "timespan",
    };

    /// <summary>
    /// Redacts supplier text for a log or a <see cref="ProviderError"/> message: as JSON when it parses (denied keys,
    /// then value patterns), otherwise as plain text (value patterns), clipped to <paramref name="max"/> characters.
    /// </summary>
    public static RedactedText Redact(string? text, int max = DefaultMaxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return RedactedText.Of(string.Empty);
        }

        var redacted = TryRedactJson(text) ?? Mask(text);
        return RedactedText.Of(redacted.Length <= max ? redacted : redacted[..Math.Max(0, max)]);
    }

    /// <summary>
    /// Text an adapter built itself from codes (an HTTP status, a supplier's error type and code): kept as it is when it
    /// holds only code characters (letters, digits, space and _ : / . , ( ) -), up to <see cref="MaxCodeLength"/>;
    /// anything else is redacted like supplier text.
    /// </summary>
    public static RedactedText Code(string safeCode) =>
        safeCode.Length <= MaxCodeLength && safeCode.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or ':' or '/' or '.' or ',' or '(' or ')' or '-')
            ? RedactedText.Of(safeCode)
            : Redact(safeCode, MaxCodeLength);

    private static string? TryRedactJson(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is not ('{' or '['))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text) is { } node ? Walk(node)?.ToJsonString() ?? "null" : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonNode? Walk(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    obj[key] = IsDenied(key) ? JsonValue.Create(_redacted) : value is null ? null : Walk(value.DeepClone());
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    array[i] = array[i] is { } element ? Walk(element.DeepClone()) : null;
                }

                return array;
            case JsonValue value when value.TryGetValue<string>(out var s):
                return JsonValue.Create(Mask(s));
            case JsonValue value:
                // A number written as one (e.g. a card number sent as a JSON number) is masked like text.
                var raw = value.ToJsonString();
                var masked = Mask(raw);
                return masked == raw ? JsonNode.Parse(raw) : JsonValue.Create(masked);
            default:
                return node;
        }
    }

    private static bool IsDenied(string key)
    {
        var normalised = string.Concat(key.Where(c => c is not ('_' or '-'))).ToLowerInvariant();
        if (_allowedKeys.Contains(normalised))
        {
            return false;
        }

        return _deniedKeys.Contains(normalised)
            || _sensitiveStems.Any(stem => normalised.Contains(stem, StringComparison.Ordinal))
            || _sensitiveSuffixes.Any(stem => normalised.EndsWith(stem, StringComparison.Ordinal));
    }

    // Dates first (their digits must not join a card-like run), then e-mail addresses, card-like runs (13 or more digits,
    // single spaces or hyphens between them, as AuditReasons refuses them), international phone numbers and national
    // phone-like runs (9 or more digits, separators allowed).
    private static string Mask(string text)
    {
        var masked = DatePattern().Replace(text, "[date]");
        masked = EmailPattern().Replace(masked, "[email]");
        masked = CardLikePattern().Replace(masked, "[number]");
        masked = PhonePattern().Replace(masked, "[phone]");
        return NationalPhonePattern().Replace(masked, "[phone]");
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<!\d)\d(?:[ -]?\d){12,}(?!\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CardLikePattern();

    [GeneratedRegex(@"\+(?:[ ().-]?\d){7,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhonePattern();

    // Not after a letter, digit or '_' (so ids like off_123456789 survive), and not followed by a digit.
    [GeneratedRegex(@"(?<![\w])\(?\d(?:[ ().-]{0,2}\d){8,}(?!\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NationalPhonePattern();
}
