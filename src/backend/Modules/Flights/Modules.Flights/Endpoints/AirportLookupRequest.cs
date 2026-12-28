using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace TravelBooking.Modules.Flights.Endpoints;

/// <summary>
/// An airport lookup (CUS-03), from the query string. Public because the .NET 10 validation source generator skips
/// internal types (ADR 0003). Letters (any script, with accents), spaces and the punctuation of place names only.
/// </summary>
public sealed class AirportLookupRequest : IValidatableObject
{
    public const int MinimumQueryLength = 2;
    public const int MaximumQueryLength = 50;
    public const int DefaultLimit = 8;
    public const int MaximumLimit = 10;

    /// <summary>What the customer typed: a city, an airport name, or an IATA code, for example "Tunis" or "cdg".</summary>
    [FromQuery(Name = "query")]
    [Required]
    [StringLength(MaximumQueryLength, MinimumLength = MinimumQueryLength)]
    [RegularExpression(@"^[\p{L}\p{M} '’.\-]+$", ErrorMessage = "Must contain letters, spaces, apostrophes, dots or hyphens only.")]
    public string? Query { get; init; }

    /// <summary>At most this many airports; 8 when omitted.</summary>
    [FromQuery(Name = "limit")]
    [Range(1, MaximumLimit)]
    public int? Limit { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Query is not null && Query.Trim().Length < MinimumQueryLength)
        {
            yield return new ValidationResult($"Must be at least {MinimumQueryLength} characters.", [nameof(Query)]);
        }
    }
}
