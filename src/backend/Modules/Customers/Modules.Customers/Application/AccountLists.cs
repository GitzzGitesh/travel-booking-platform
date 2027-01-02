using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.Application;

/// <summary>The customer's wishlist, price alerts, signed-in devices, read notices and deletion request (ADR 0062).</summary>
internal interface IAccountListsStore
{
    Task<IReadOnlyList<WishlistItem>> ListWishlistAsync(string customerId, CancellationToken cancellationToken);

    Task<IReadOnlyList<PriceAlert>> ListAlertsAsync(string customerId, CancellationToken cancellationToken);

    /// <summary>An alert by id, whoever owns it (the caller checks the owner), tracked.</summary>
    Task<PriceAlert?> FindAlertAsync(Guid alertId, CancellationToken cancellationToken);

    Task<bool> DeleteWishlistItemAsync(string customerId, Guid itemId, CancellationToken cancellationToken);

    Task<bool> DeleteAlertAsync(string customerId, Guid alertId, CancellationToken cancellationToken);

    /// <summary>Makes this saved traveller the customer's default, in one statement; false when it is not theirs.</summary>
    Task<bool> SetDefaultTravellerAsync(string customerId, Guid travellerId, CancellationToken cancellationToken);

    /// <summary>The keys of the notices the customer has read, newest first.</summary>
    Task<IReadOnlyList<string>> ListReadNoticesAsync(string customerId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SignedInDevice>> ListDevicesAsync(string customerId, DateTimeOffset signedInAfter, CancellationToken cancellationToken);

    Task<SignedInDevice?> FindDeviceAsync(Guid deviceId, CancellationToken cancellationToken);

    Task SeenAsync(Guid deviceId, DateTimeOffset at, CancellationToken cancellationToken);

    Task<bool> DeleteDeviceAsync(string customerId, Guid deviceId, CancellationToken cancellationToken);

    /// <summary>Forgets the customer's sessions that can no longer be used.</summary>
    Task DeleteDevicesSignedInBeforeAsync(string customerId, DateTimeOffset before, CancellationToken cancellationToken);

    Task<AccountDeletionRequest?> FindDeletionRequestAsync(string customerId, CancellationToken cancellationToken);

    void Add(object row);

    void Remove(AccountDeletionRequest request);

    /// <summary>Saves; false (and nothing tracked any more) when another request saved the same row first.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>Saving and listing what the customer keeps on their account (ADR 0062). Always the signed-in customer's own.</summary>
internal sealed class AccountListsHandler(IAccountListsStore store, TimeProvider timeProvider)
{
    /// <summary>Saves a result; the same flight or room is kept once, with the price first seen.</summary>
    public async Task<Result<WishlistItem, AccountFailure>> SaveToWishlistAsync(
        string customerId, Guid itemId, string product, string matchKey, string title, string detail, string search, SeenPrice price, CancellationToken cancellationToken)
    {
        var items = await store.ListWishlistAsync(customerId, cancellationToken);
        if (Same(items) is { } saved)
        {
            return Result<WishlistItem, AccountFailure>.Success(saved);
        }

        if (items.Count >= WishlistItem.MaxPerCustomer)
        {
            return Result<WishlistItem, AccountFailure>.Failure(AccountFailure.LimitReached);
        }

        var item = WishlistItem.For(itemId, customerId, product, matchKey, title, detail, search, price, timeProvider.GetUtcNow());
        store.Add(item);
        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<WishlistItem, AccountFailure>.Success(item);
        }

        // A parallel save of the same one came first: that is the outcome asked for.
        return Same(await store.ListWishlistAsync(customerId, cancellationToken)) is { } first
            ? Result<WishlistItem, AccountFailure>.Success(first)
            : Result<WishlistItem, AccountFailure>.Failure(AccountFailure.Conflict);

        WishlistItem? Same(IReadOnlyList<WishlistItem> all) => all.FirstOrDefault(i => i.Product == product && i.MatchKey == matchKey);
    }

    /// <summary>Sets an alert, or changes the price an existing one waits for. One alert per route and dates.</summary>
    public async Task<Result<PriceAlert, AccountFailure>> SaveAlertAsync(
        string customerId, Guid alertId, string origin, string destination, DateOnly departure, DateOnly? back, SeenPrice start, decimal target, CancellationToken cancellationToken)
    {
        var alerts = await store.ListAlertsAsync(customerId, cancellationToken);
        if (alerts.FirstOrDefault(a => a.Origin == origin && a.Destination == destination && a.DepartureDate == departure && a.ReturnDate == back) is { } same)
        {
            if (same.Currency != start.Currency)
            {
                return Result<PriceAlert, AccountFailure>.Failure(AccountFailure.Conflict);
            }

            var tracked = await store.FindAlertAsync(same.Id, cancellationToken);
            tracked?.WaitFor(target);
            return tracked is not null && await store.TrySaveAsync(cancellationToken)
                ? Result<PriceAlert, AccountFailure>.Success(tracked)
                : Result<PriceAlert, AccountFailure>.Failure(AccountFailure.Conflict);
        }

        if (alerts.Count >= PriceAlert.MaxPerCustomer)
        {
            return Result<PriceAlert, AccountFailure>.Failure(AccountFailure.LimitReached);
        }

        var alert = PriceAlert.For(alertId, customerId, origin, destination, departure, back, start, target, timeProvider.GetUtcNow());
        store.Add(alert);
        return await store.TrySaveAsync(cancellationToken)
            ? Result<PriceAlert, AccountFailure>.Success(alert)
            : Result<PriceAlert, AccountFailure>.Failure(AccountFailure.Conflict);
    }

    /// <summary>Marks notices as read; one already read stays as it is.</summary>
    public async Task<bool> ReadAsync(string customerId, IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var read = await store.ListReadNoticesAsync(customerId, cancellationToken);
            foreach (var key in keys.Distinct(StringComparer.Ordinal).Except(read, StringComparer.Ordinal))
            {
                store.Add(ReadNotice.For(customerId, key, timeProvider.GetUtcNow()));
            }

            if (await store.TrySaveAsync(cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The customer's request to delete their account: recorded and audited, and withdrawn the same way.</summary>
internal sealed partial class AccountDeletionHandler(
    IAccountListsStore lists, ICustomerAccountStore account, TimeProvider timeProvider, ILogger<AccountDeletionHandler> logger)
{
    public async Task<AccountDeletionRequest?> RequestAsync(string customerId, AuditSource source, CancellationToken cancellationToken)
    {
        if (await lists.FindDeletionRequestAsync(customerId, cancellationToken) is { } open)
        {
            return open;
        }

        var request = AccountDeletionRequest.For(customerId, timeProvider.GetUtcNow());
        lists.Add(request);
        Audit(customerId, "customer.account.deletion-requested", source);
        if (!await lists.TrySaveAsync(cancellationToken))
        {
            return await lists.FindDeletionRequestAsync(customerId, cancellationToken);
        }

        LogRequested(logger, customerId);
        return request;
    }

    public async Task<bool> WithdrawAsync(string customerId, AuditSource source, CancellationToken cancellationToken)
    {
        if (await lists.FindDeletionRequestAsync(customerId, cancellationToken) is not { } open)
        {
            return true;
        }

        lists.Remove(open);
        Audit(customerId, "customer.account.deletion-withdrawn", source);
        return await lists.TrySaveAsync(cancellationToken);
    }

    private void Audit(string customerId, string action, AuditSource source) =>
        account.Audit(AuditEntry.For(source, timeProvider.GetUtcNow(), AccountAudit.Actor(customerId), action, AccountAudit.ProfileTarget(customerId), null, null));

    [LoggerMessage(Level = LogLevel.Warning, EventName = "AccountDeletionRequested",
        Message = "Customer {CustomerId} asked us to delete their account (runbook personal-data-retention)")]
    private static partial void LogRequested(ILogger logger, string customerId);
}
