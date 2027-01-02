namespace TravelBooking.Modules.Customers.Application;

internal enum WalletEntryKind
{
    Credit,
    Debit,
    Refund,
    Promo,
}

/// <param name="Amount">Signed: what the entry added to (or took from) the balance.</param>
internal sealed record WalletEntry(Guid Id, WalletEntryKind Kind, string Text, decimal Amount, DateTimeOffset At);

internal sealed record WalletState(string Currency, decimal Balance, IReadOnlyList<WalletEntry> Entries);

/// <summary>How an order's total would be shared between the wallet and the card.</summary>
internal sealed record WalletShare(decimal FromWallet, decimal FromCard)
{
    /// <summary>The wallet first, the card for the rest. Null when the wallet is in another currency or empty.</summary>
    public static WalletShare? Of(WalletState wallet, decimal total, string currency)
    {
        if (wallet.Currency != currency || wallet.Balance <= 0 || total <= 0)
        {
            return null;
        }

        var fromWallet = Math.Min(wallet.Balance, total);
        return new WalletShare(fromWallet, total - fromWallet);
    }
}

/// <summary>
/// The customer's wallet (ADR 0062). There is none yet: no money is stored, added or spent. Production has
/// <see cref="NoCustomerWallet"/>; Development shows <see cref="SampleCustomerWallet"/>, so the pages can be tried.
/// </summary>
internal interface ICustomerWallet
{
    /// <summary>The wallet, or null when wallets are not offered.</summary>
    WalletState? Find(string customerId);
}

internal sealed class NoCustomerWallet : ICustomerWallet
{
    public WalletState? Find(string customerId) => null;
}

/// <summary>Development only: the same example entries for everyone.</summary>
internal sealed class SampleCustomerWallet(TimeProvider timeProvider) : ICustomerWallet
{
    private const string _currency = "TND";

    public WalletState? Find(string customerId)
    {
        var today = new DateTimeOffset(timeProvider.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        IReadOnlyList<WalletEntry> entries =
        [
            Entry(4, WalletEntryKind.Debit, "Used for a hotel stay", -60m, today.AddDays(-2)),
            Entry(3, WalletEntryKind.Refund, "Refund for a cancelled flight", 120.5m, today.AddDays(-9)),
            Entry(2, WalletEntryKind.Promo, "Welcome credit", 25m, today.AddDays(-30)),
            Entry(1, WalletEntryKind.Credit, "Money added", 100m, today.AddDays(-31)),
        ];
        return new WalletState(_currency, entries.Sum(e => e.Amount), entries);
    }

    private static WalletEntry Entry(int number, WalletEntryKind kind, string text, decimal amount, DateTimeOffset at) =>
        new(new Guid(number, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]), kind, text, amount, at);
}
