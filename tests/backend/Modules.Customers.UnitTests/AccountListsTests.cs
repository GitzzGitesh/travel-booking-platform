using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.UnitTests;

/// <summary>ADR 0062: a device's short name, and how a total is shared with the (example) wallet.</summary>
public sealed class AccountListsTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36", "Chrome on Windows")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0) Chrome/140.0 Safari/537.36 Edg/140.0", "Edge on Windows")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X) Version/19.0 Mobile Safari/604.1", "Safari on iPhone")]
    [InlineData("<script>alert(1)</script>", "A browser")]
    [InlineData(null, "A browser")]
    public void A_device_is_named_from_fixed_words_only(string? userAgent, string name) =>
        SignedInDevice.NameOf(userAgent).ShouldBe(name);

    [Theory]
    [InlineData(100, 30, 30, 70)]
    [InlineData(100, 250.5, 100, 0)]
    public void The_wallet_pays_first_and_the_card_the_rest(decimal total, decimal balance, decimal fromWallet, decimal fromCard) =>
        WalletShare.Of(new WalletState("TND", balance, []), total, "TND").ShouldBe(new WalletShare(fromWallet, fromCard));

    [Theory]
    [InlineData(0, "TND")]
    [InlineData(50, "EUR")]
    public void An_empty_wallet_or_another_currency_pays_nothing(decimal balance, string currency) =>
        WalletShare.Of(new WalletState("TND", balance, []), 100, currency).ShouldBeNull();
}
