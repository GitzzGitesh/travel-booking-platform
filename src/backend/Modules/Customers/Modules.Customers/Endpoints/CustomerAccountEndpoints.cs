using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.Endpoints;

/// <summary>The customer's profile: every field optional; null (or empty) clears it, and all null erases the profile.</summary>
public sealed class SaveProfileRequest
{
    [StringLength(PersonalDataRules.MaxNameLength)]
    public string? DisplayName { get; init; }

    [StringLength(PersonalDataRules.MaxEmailLength)]
    public string? ContactEmail { get; init; }

    /// <summary>E.164, e.g. +21620123456.</summary>
    [StringLength(PersonalDataRules.MaxPhoneLength)]
    public string? ContactPhone { get; init; }
}

/// <summary>An email marketing decision, against the wording version the customer was shown.</summary>
public sealed class SetMarketingConsentRequest
{
    [Required]
    public bool? OptIn { get; init; }

    [Required]
    [StringLength(64)]
    public string? WordingVersion { get; init; }
}

/// <summary>A co-traveller as on their travel document (no document), with the consent wording version confirmed.</summary>
public sealed class SaveSavedTravellerRequest
{
    [Required]
    [StringLength(PersonalDataRules.MaxNameLength)]
    public string? GivenNames { get; init; }

    [Required]
    [StringLength(PersonalDataRules.MaxNameLength)]
    public string? Surname { get; init; }

    [Required]
    public DateOnly? DateOfBirth { get; init; }

    [Required]
    public TravellerGenderType? Gender { get; init; }

    [Required]
    [StringLength(64)]
    public string? ConsentWordingVersion { get; init; }
}

/// <summary>
/// The signed-in customer's own account (ADR 0051): profile, marketing consent and saved travellers, always for
/// <c>me</c> (the customer id comes from the session or token only, never the route). Problems name the fields, never
/// their values; nothing here is logged.
/// </summary>
internal static class CustomerAccountEndpoints
{
    public static async Task<Ok<ProfileResponse>> GetProfile(ClaimsPrincipal user, CustomerProfileQuery query, CancellationToken cancellationToken) =>
        TypedResults.Ok(ProfileResponse.From(await query.GetAsync(user.CustomerId()!, cancellationToken)));

    public static async Task<Results<Ok<ProfileResponse>, ValidationProblem, ProblemHttpResult>> SaveProfile(
        SaveProfileRequest request, ClaimsPrincipal user, HttpContext http, SaveProfileHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new SaveProfile(user.CustomerId()!, Blank(request.DisplayName), Blank(request.ContactEmail), Blank(request.ContactPhone), AuditSources.From(http)),
            cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(ProfileResponse.From(result.Value)) : ProfileProblem(result.Error);
    }

    public static async Task<Results<NoContent, ProblemHttpResult>> EraseProfile(
        ClaimsPrincipal user, HttpContext http, EraseProfileHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(user.CustomerId()!, AuditSources.From(http), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : Conflict();
    }

    public static async Task<Ok<MarketingConsentResponse>> GetMarketingConsent(
        ClaimsPrincipal user, MarketingConsentQuery query, CancellationToken cancellationToken) =>
        TypedResults.Ok(MarketingConsentResponse.From(await query.GetAsync(user.CustomerId()!, cancellationToken)));

    public static async Task<Results<Ok<MarketingConsentResponse>, ProblemHttpResult>> SetMarketingConsent(
        SetMarketingConsentRequest request, ClaimsPrincipal user, SetMarketingConsentHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(user.CustomerId()!, request.OptIn!.Value, request.WordingVersion!, cancellationToken);
        return result.IsSuccess
            ? TypedResults.Ok(MarketingConsentResponse.From(result.Value))
            : result.Error switch
            {
                AccountFailure.WordingOutdated => WordingOutdated(),
                AccountFailure.ContactEmailRequired => Problem(StatusCodes.Status422UnprocessableEntity, "contact-email-required",
                    "Add a contact email to your profile before you opt in to emails."),
                _ => Conflict(),
            };
    }

    public static async Task<Ok<SavedTravellersResponse>> ListTravellers(ClaimsPrincipal user, SavedTravellersQuery query, CancellationToken cancellationToken) =>
        TypedResults.Ok(SavedTravellersResponse.From(await query.ListAsync(user.CustomerId()!, cancellationToken)));

    public static async Task<Results<Created<SavedTravellerResponse>, Ok<SavedTravellerResponse>, ValidationProblem, ProblemHttpResult>> SaveTraveller(
        Guid travellerId, SaveSavedTravellerRequest request, ClaimsPrincipal user, HttpContext http, SaveSavedTravellerHandler handler,
        CancellationToken cancellationToken)
    {
        var details = new SavedTravellerDetails(
            request.GivenNames!, request.Surname!, request.DateOfBirth!.Value, OrderTravellersEndpoints.Gender(request.Gender!.Value));
        var result = await handler.HandleAsync(
            new SaveSavedTraveller(user.CustomerId()!, travellerId, details, request.ConsentWordingVersion!, AuditSources.From(http)), cancellationToken);
        if (result.IsSuccess)
        {
            var body = SavedTravellerResponse.From(result.Value.Traveller);
            return result.Value.Created ? TypedResults.Created((string?)null, body) : TypedResults.Ok(body);
        }

        return result.Error switch
        {
            AccountFailure.InvalidDetails => TypedResults.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    ["traveller"] = ["Give the names in Latin letters as on the travel document, a date of birth from 1900 and not in the future, and a gender."],
                },
                title: "Check the traveller's details.",
                type: "invalid-traveller-details"),
            AccountFailure.NotFound => NotFound(),
            AccountFailure.LimitReached => Problem(StatusCodes.Status409Conflict, "saved-traveller-limit",
                $"You can save up to {SavedTraveller.MaxPerCustomer} travellers. Delete one to add another."),
            AccountFailure.WordingOutdated => WordingOutdated(),
            _ => Conflict(),
        };
    }

    public static async Task<Results<NoContent, ProblemHttpResult>> DeleteTraveller(
        Guid travellerId, ClaimsPrincipal user, HttpContext http, DeleteSavedTravellerHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(user.CustomerId()!, travellerId, AuditSources.From(http), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.Error is AccountFailure.NotFound ? NotFound() : Conflict();
    }

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    // The field that failed and a generic hint: never the value given.
    private static Results<Ok<ProfileResponse>, ValidationProblem, ProblemHttpResult> ProfileProblem(AccountFailure failure) => failure switch
    {
        AccountFailure.InvalidName => Invalid("displayName", "Use up to 60 characters, with no spaces at the start or end."),
        AccountFailure.InvalidEmail => Invalid("contactEmail", "Enter an email address such as name@example.com."),
        AccountFailure.InvalidPhone => Invalid("contactPhone", "Enter the phone number with its country code, such as +21620123456."),
        _ => Conflict(),
    };

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] }, title: "Check your details.", type: "invalid-profile");

    private static ProblemHttpResult WordingOutdated() => Problem(StatusCodes.Status409Conflict, "consent-wording-outdated",
        "The consent text has changed. Read the new text and confirm again.");

    private static ProblemHttpResult NotFound() => Problem(StatusCodes.Status404NotFound, "saved-traveller-not-found", "This saved traveller was not found.");

    private static ProblemHttpResult Conflict() => Problem(StatusCodes.Status409Conflict, "concurrency-conflict",
        "Your details were changed at the same time. Please try again.");

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <summary>The profile; every field null when none is kept.</summary>
internal sealed record ProfileResponse(string? DisplayName, string? ContactEmail, string? ContactPhone, DateTimeOffset? UpdatedAt)
{
    public static ProfileResponse From(ProfileState state) => new(state.DisplayName, state.ContactEmail, state.ContactPhone, state.UpdatedAt);

    public override string ToString() => "ProfileResponse";
}

/// <summary>The email marketing state and the current wording to show beside it (and send back with an opt-in).</summary>
internal sealed record MarketingConsentResponse(ChannelConsentResponse Email, ConsentWordingResponse Wording)
{
    public static MarketingConsentResponse From(MarketingConsentState state) => new(
        new ChannelConsentResponse(state.OptedIn, state.WordingVersion, state.ChangedAt),
        new ConsentWordingResponse(ConsentWordings.MarketingEmail.Version, ConsentWordings.MarketingEmail.Text));
}

/// <param name="OptedIn">False until the customer explicitly opts in.</param>
/// <param name="WordingVersion">The wording of the latest decision; null when never decided.</param>
/// <param name="ChangedAt">When the latest decision was recorded; null when never decided.</param>
internal sealed record ChannelConsentResponse(bool OptedIn, string? WordingVersion, DateTimeOffset? ChangedAt);

internal sealed record ConsentWordingResponse(string Version, string Text);

/// <summary>The saved travellers, newest first (no document fields, ever), and the consent wording to confirm when adding one.</summary>
internal sealed record SavedTravellersResponse(IReadOnlyList<SavedTravellerResponse> Travellers, int MaxTravellers, ConsentWordingResponse ConsentWording)
{
    public static SavedTravellersResponse From(IReadOnlyList<SavedTraveller> travellers) => new(
        [.. travellers.Select(SavedTravellerResponse.From)],
        SavedTraveller.MaxPerCustomer,
        new ConsentWordingResponse(ConsentWordings.SavedTraveller.Version, ConsentWordings.SavedTraveller.Text));
}

internal sealed record SavedTravellerResponse(
    Guid TravellerId, string GivenNames, string Surname, DateOnly DateOfBirth, TravellerGenderType Gender, string ConsentWordingVersion, DateTimeOffset ConsentedAt,
    bool IsDefault = false)
{
    public static SavedTravellerResponse From(SavedTraveller traveller) => new(
        traveller.Id, traveller.GivenNames, traveller.Surname, traveller.DateOfBirth,
        traveller.Gender is TravellerGender.Male ? TravellerGenderType.Male : TravellerGenderType.Female,
        traveller.ConsentWordingVersion, traveller.ConsentedAt, traveller.IsDefault);

    public override string ToString() => $"SavedTravellerResponse {{ TravellerId = {TravellerId} }}";
}
