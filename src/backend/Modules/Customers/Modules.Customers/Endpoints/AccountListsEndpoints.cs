using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.Endpoints;

/// <summary>Formats shared by the account lists' requests.</summary>
internal static class AccountFormats
{
    public const string Amount = @"^[0-9]{1,12}(\.[0-9]{1,4})?$";
    public const string Currency = "^[A-Z]{3}$";
    public const string Airport = "^[A-Z]{3}$";
    public const string Search = @"^[A-Za-z0-9=&,_\-]+$";
    public const string NoticeKey = @"^[A-Za-z0-9:_\-]+$";

    public static decimal Money(string amount) => decimal.Parse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}

/// <summary>A flight or room to keep, as shown in the results. Its price is kept to compare later and never charged.</summary>
public sealed class SaveWishlistItemRequest
{
    [Required]
    [RegularExpression("^(Flight|Hotel)$")]
    public string? Product { get; init; }

    [Required]
    [StringLength(WishlistItem.MaxKeyLength)]
    public string? MatchKey { get; init; }

    [Required]
    [StringLength(WishlistItem.MaxTitleLength)]
    public string? Title { get; init; }

    [Required]
    [StringLength(WishlistItem.MaxDetailLength)]
    public string? Detail { get; init; }

    /// <summary>The search that finds it again, as a query string.</summary>
    [Required]
    [StringLength(WishlistItem.MaxSearchLength)]
    [RegularExpression(AccountFormats.Search)]
    public string? Search { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Amount)]
    public string? PriceAmount { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Currency)]
    public string? PriceCurrency { get; init; }
}

/// <summary>A route and dates to watch, the lowest price shown now, and the price to wait for.</summary>
public sealed class SavePriceAlertRequest : IValidatableObject
{
    [Required]
    [RegularExpression(AccountFormats.Airport)]
    public string? Origin { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Airport)]
    public string? Destination { get; init; }

    [Required]
    public DateOnly? DepartureDate { get; init; }

    public DateOnly? ReturnDate { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Amount)]
    public string? StartAmount { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Amount)]
    public string? TargetAmount { get; init; }

    [Required]
    [RegularExpression(AccountFormats.Currency)]
    public string? Currency { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Origin == Destination)
        {
            yield return new ValidationResult("The two airports must differ.", [nameof(Destination)]);
        }

        if (ReturnDate < DepartureDate)
        {
            yield return new ValidationResult("The return is on or after the departure.", [nameof(ReturnDate)]);
        }

        if (TargetAmount is { } target && target.All(c => c is '0' or '.'))
        {
            yield return new ValidationResult("Enter a price above zero.", [nameof(TargetAmount)]);
        }
    }
}

/// <summary>The notices the customer has read.</summary>
public sealed class ReadNoticesRequest : IValidatableObject
{
    public const int MaxKeys = 100;

    [Required]
    [MaxLength(MaxKeys)]
    public IReadOnlyList<string>? Keys { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var key = new RegularExpressionAttribute(AccountFormats.NoticeKey);
        if (Keys?.Any(k => string.IsNullOrEmpty(k) || k.Length > ReadNotice.MaxKeyLength || !key.IsValid(k)) == true)
        {
            yield return new ValidationResult("A notice key is not valid.", [nameof(Keys)]);
        }
    }
}

/// <summary>
/// What the signed-in customer keeps on their account (ADR 0062): wishlist, price alerts, signed-in devices, read
/// notices, the wallet and a request to delete the account. Always for <c>me</c>; another customer's id is not found.
/// </summary>
internal static class AccountListsEndpoints
{
    public static void Map(RouteGroupBuilder me)
    {
        me.MapGet("/wishlist", ListWishlist).WithName("ListWishlist").ProducesProblem(StatusCodes.Status401Unauthorized);
        Writes(me.MapPut("/wishlist/{itemId:guid}", SaveToWishlist).WithName("SaveWishlistItem").ProducesValidationProblem());
        Writes(me.MapDelete("/wishlist/{itemId:guid}", RemoveFromWishlist).WithName("DeleteWishlistItem"));

        me.MapGet("/price-alerts", ListAlerts).WithName("ListPriceAlerts").ProducesProblem(StatusCodes.Status401Unauthorized);
        Writes(me.MapPut("/price-alerts/{alertId:guid}", SaveAlert).WithName("SavePriceAlert").ProducesValidationProblem());
        Writes(me.MapDelete("/price-alerts/{alertId:guid}", RemoveAlert).WithName("DeletePriceAlert"));

        me.MapGet("/devices", ListDevices).WithName("ListSignedInDevices").ProducesProblem(StatusCodes.Status401Unauthorized);
        Writes(me.MapDelete("/devices/{deviceId:guid}", SignOutDevice).WithName("SignOutDevice"));

        me.MapGet("/read-notices", ListReadNotices).WithName("ListReadNotices").ProducesProblem(StatusCodes.Status401Unauthorized);
        Writes(me.MapPut("/read-notices", Read).WithName("MarkNoticesRead").ProducesValidationProblem());

        Writes(me.MapPut("/travellers/{travellerId:guid}/default", SetDefaultTraveller).WithName("SetDefaultTraveller")
            .ProducesProblem(StatusCodes.Status404NotFound));

        me.MapGet("/deletion-request", GetDeletionRequest).WithName("GetAccountDeletionRequest").ProducesProblem(StatusCodes.Status401Unauthorized);
        Writes(me.MapPut("/deletion-request", RequestDeletion).WithName("RequestAccountDeletion"));
        Writes(me.MapDelete("/deletion-request", WithdrawDeletion).WithName("WithdrawAccountDeletion"));

        me.MapGet("/wallet", GetWallet).WithName("GetWallet")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized);
    }

    private static void Writes(RouteHandlerBuilder endpoint) => endpoint
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

    public static async Task<Ok<WishlistResponse>> ListWishlist(ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(new WishlistResponse(
            [.. (await store.ListWishlistAsync(user.CustomerId()!, cancellationToken)).Select(WishlistItemResponse.From)], WishlistItem.MaxPerCustomer));

    public static async Task<Results<Ok<WishlistItemResponse>, ProblemHttpResult>> SaveToWishlist(
        Guid itemId, SaveWishlistItemRequest request, ClaimsPrincipal user, AccountListsHandler handler, CancellationToken cancellationToken)
    {
        var saved = await handler.SaveToWishlistAsync(user.CustomerId()!, itemId, request.Product!, request.MatchKey!, request.Title!, request.Detail!,
            request.Search!, new SeenPrice(AccountFormats.Money(request.PriceAmount!), request.PriceCurrency!), cancellationToken);
        return saved.IsSuccess ? TypedResults.Ok(WishlistItemResponse.From(saved.Value)) : Refused(saved.Error);
    }

    // Removing what is already gone is the outcome asked for.
    public static async Task<NoContent> RemoveFromWishlist(Guid itemId, ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken)
    {
        await store.DeleteWishlistItemAsync(user.CustomerId()!, itemId, cancellationToken);
        return TypedResults.NoContent();
    }

    public static async Task<Ok<PriceAlertsResponse>> ListAlerts(ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(new PriceAlertsResponse(
            [.. (await store.ListAlertsAsync(user.CustomerId()!, cancellationToken)).Select(PriceAlertResponse.From)], PriceAlert.MaxPerCustomer));

    public static async Task<Results<Ok<PriceAlertResponse>, ProblemHttpResult>> SaveAlert(
        Guid alertId, SavePriceAlertRequest request, ClaimsPrincipal user, AccountListsHandler handler, CancellationToken cancellationToken)
    {
        var saved = await handler.SaveAlertAsync(user.CustomerId()!, alertId, request.Origin!, request.Destination!, request.DepartureDate!.Value, request.ReturnDate,
            new SeenPrice(AccountFormats.Money(request.StartAmount!), request.Currency!), AccountFormats.Money(request.TargetAmount!), cancellationToken);
        return saved.IsSuccess ? TypedResults.Ok(PriceAlertResponse.From(saved.Value)) : Refused(saved.Error);
    }

    public static async Task<NoContent> RemoveAlert(Guid alertId, ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken)
    {
        await store.DeleteAlertAsync(user.CustomerId()!, alertId, cancellationToken);
        return TypedResults.NoContent();
    }

    public static async Task<Ok<DevicesResponse>> ListDevices(
        ClaimsPrincipal user, HttpContext http, IAccountListsStore store, IOptionsMonitor<CustomerSessionOptions> options, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var current = CustomerSessions.DeviceOf(http);
        var devices = await store.ListDevicesAsync(user.CustomerId()!, timeProvider.GetUtcNow() - options.CurrentValue.MaxLifetime, cancellationToken);
        return TypedResults.Ok(new DevicesResponse(
            [.. devices.Select(d => new DeviceResponse(d.Id, d.Name, d.SignedInAt, d.LastSeenAt, d.Id == current))]));
    }

    public static async Task<NoContent> SignOutDevice(
        Guid deviceId, ClaimsPrincipal user, HttpContext http, IAccountListsStore store, CancellationToken cancellationToken)
    {
        await store.DeleteDeviceAsync(user.CustomerId()!, deviceId, cancellationToken);
        if (deviceId == CustomerSessions.DeviceOf(http))
        {
            await http.SignOutAsync(CustomerIdentity.SessionScheme);
        }

        return TypedResults.NoContent();
    }

    public static async Task<Ok<ReadNoticesResponse>> ListReadNotices(ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(new ReadNoticesResponse(await store.ListReadNoticesAsync(user.CustomerId()!, cancellationToken)));

    public static async Task<Results<NoContent, ProblemHttpResult>> Read(
        ReadNoticesRequest request, ClaimsPrincipal user, AccountListsHandler handler, CancellationToken cancellationToken) =>
        await handler.ReadAsync(user.CustomerId()!, request.Keys!, cancellationToken) ? TypedResults.NoContent() : Refused(AccountFailure.Conflict);

    public static async Task<Results<NoContent, ProblemHttpResult>> SetDefaultTraveller(
        Guid travellerId, ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken) =>
        await store.SetDefaultTravellerAsync(user.CustomerId()!, travellerId, cancellationToken)
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "saved-traveller-not-found", "This saved traveller was not found.");

    public static async Task<Ok<DeletionRequestResponse>> GetDeletionRequest(ClaimsPrincipal user, IAccountListsStore store, CancellationToken cancellationToken) =>
        TypedResults.Ok(new DeletionRequestResponse((await store.FindDeletionRequestAsync(user.CustomerId()!, cancellationToken))?.RequestedAt));

    public static async Task<Results<Ok<DeletionRequestResponse>, ProblemHttpResult>> RequestDeletion(
        ClaimsPrincipal user, HttpContext http, AccountDeletionHandler handler, CancellationToken cancellationToken) =>
        await handler.RequestAsync(user.CustomerId()!, AuditSources.From(http), cancellationToken) is { } request
            ? TypedResults.Ok(new DeletionRequestResponse(request.RequestedAt))
            : Refused(AccountFailure.Conflict);

    public static async Task<Results<NoContent, ProblemHttpResult>> WithdrawDeletion(
        ClaimsPrincipal user, HttpContext http, AccountDeletionHandler handler, CancellationToken cancellationToken) =>
        await handler.WithdrawAsync(user.CustomerId()!, AuditSources.From(http), cancellationToken) ? TypedResults.NoContent() : Refused(AccountFailure.Conflict);

    // With an order's total, also how it would be shared. Shown only: checkout charges what the order says.
    public static Results<Ok<WalletResponse>, ProblemHttpResult> GetWallet(
        ClaimsPrincipal user, ICustomerWallet wallets, string? total = null, string? currency = null)
    {
        if ((total is not null && !new RegularExpressionAttribute(AccountFormats.Amount).IsValid(total)) || total == string.Empty
            || (currency is not null && !new RegularExpressionAttribute(AccountFormats.Currency).IsValid(currency)))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", "total is a decimal amount and currency an ISO 4217 code.");
        }

        if (wallets.Find(user.CustomerId()!) is not { } wallet)
        {
            return TypedResults.Ok(new WalletResponse(false, null, [], null));
        }

        var share = total is null || currency is null ? null : WalletShare.Of(wallet, AccountFormats.Money(total), currency);
        return TypedResults.Ok(new WalletResponse(
            true,
            AccountAmountResponse.Of(wallet.Balance, wallet.Currency),
            [.. wallet.Entries.Select(e => new WalletEntryResponse(e.Id, e.Kind.ToString(), e.Text, AccountAmountResponse.Of(e.Amount, wallet.Currency), e.At))],
            share is null
                ? null
                : new WalletShareResponse(AccountAmountResponse.Of(share.FromWallet, wallet.Currency), AccountAmountResponse.Of(share.FromCard, wallet.Currency))));
    }

    private static ProblemHttpResult Refused(AccountFailure failure) => failure is AccountFailure.LimitReached
        ? Problem(StatusCodes.Status409Conflict, "account-list-limit", "This list is full. Remove something to add another.")
        : Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "This was changed at the same time. Please try again.");

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <summary>An amount as a decimal string with its ISO-4217 currency (api-design rules: never a JSON number).</summary>
internal sealed record AccountAmountResponse(string Amount, string Currency)
{
    public static AccountAmountResponse Of(decimal amount, string currency) => new(amount.ToString("0.####", CultureInfo.InvariantCulture), currency);
}

internal sealed record WishlistResponse(IReadOnlyList<WishlistItemResponse> Items, int MaxItems);

/// <param name="Price">The price shown when it was saved; today's price comes from a new search.</param>
internal sealed record WishlistItemResponse(
    Guid ItemId, string Product, string MatchKey, string Title, string Detail, string Search, AccountAmountResponse Price, DateTimeOffset SavedAt)
{
    public static WishlistItemResponse From(WishlistItem item) => new(
        item.Id, item.Product, item.MatchKey, item.Title, item.Detail, item.Search, AccountAmountResponse.Of(item.PriceAmount, item.PriceCurrency), item.SavedAt);
}

internal sealed record PriceAlertsResponse(IReadOnlyList<PriceAlertResponse> Alerts, int MaxAlerts);

/// <param name="StartPrice">The lowest price when the alert was set.</param>
/// <param name="TargetPrice">The price the customer waits for.</param>
internal sealed record PriceAlertResponse(
    Guid AlertId, string Origin, string Destination, DateOnly DepartureDate, DateOnly? ReturnDate,
    AccountAmountResponse StartPrice, AccountAmountResponse TargetPrice, DateTimeOffset CreatedAt)
{
    public static PriceAlertResponse From(PriceAlert alert) => new(
        alert.Id, alert.Origin, alert.Destination, alert.DepartureDate, alert.ReturnDate,
        AccountAmountResponse.Of(alert.StartAmount, alert.Currency), AccountAmountResponse.Of(alert.TargetAmount, alert.Currency), alert.CreatedAt);
}

internal sealed record DevicesResponse(IReadOnlyList<DeviceResponse> Devices);

/// <param name="Current">The browser that asks.</param>
internal sealed record DeviceResponse(Guid DeviceId, string Name, DateTimeOffset SignedInAt, DateTimeOffset LastSeenAt, bool Current);

internal sealed record ReadNoticesResponse(IReadOnlyList<string> Keys);

/// <param name="RequestedAt">When the customer asked; null when there is no open request.</param>
internal sealed record DeletionRequestResponse(DateTimeOffset? RequestedAt);

/// <param name="Available">Whether wallets are offered at all (ADR 0062: not in production yet).</param>
/// <param name="Share">How the given total would be shared; null without one, or when the wallet cannot be used for it.</param>
internal sealed record WalletResponse(
    bool Available, AccountAmountResponse? Balance, IReadOnlyList<WalletEntryResponse> Entries, WalletShareResponse? Share);

/// <param name="Kind">Credit, Debit, Refund or Promo.</param>
/// <param name="Amount">Negative when it took money from the wallet.</param>
internal sealed record WalletEntryResponse(Guid EntryId, string Kind, string Text, AccountAmountResponse Amount, DateTimeOffset At);

internal sealed record WalletShareResponse(AccountAmountResponse FromWallet, AccountAmountResponse FromCard);
