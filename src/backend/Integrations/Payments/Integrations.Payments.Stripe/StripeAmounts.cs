using TravelBooking.BuildingBlocks;

namespace TravelBooking.Integrations.Payments.Stripe;

/// <summary>
/// Stripe's minor units (ADR 0010, 0039; PAY-04): the ISO-4217 exponent (<see cref="CurrencyMinorUnits"/>) plus Stripe's
/// own rules, exactly or not at all. An amount is NEVER rounded: rounding would charge something other than the agreed
/// total, so anything Stripe cannot take exactly is refused (F-29).
/// <para>
/// Three-decimal currencies are sent in thousandths, but Stripe requires the last digit to be 0 (a step of 10). The repo
/// holds no Stripe documentation for that rule (ADR 0006 marks it "PC"): to verify in P3 test mode. Stripe's other
/// special cases (ISK, HUF, TWD, UGX and the zero-decimal currencies) are not in <see cref="Chargeable"/>, so they stay
/// refused until they are verified.
/// </para>
/// </summary>
internal static class StripeAmounts
{
    /// <summary>Stripe's largest amount in minor units (8 digits).</summary>
    public const long MaxMinor = 99_999_999;

    /// <summary>The currencies this adapter converts, with the step their minor units must be a multiple of.</summary>
    public static readonly IReadOnlyDictionary<string, int> Chargeable = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["USD"] = 1,
        ["EUR"] = 1,
        ["GBP"] = 1,
        ["INR"] = 1,
        ["BHD"] = 10,
        ["JOD"] = 10,
        ["KWD"] = 10,
        ["OMR"] = 10,
        ["TND"] = 10,
    };

    /// <summary>The amount in Stripe's minor units, or null when Stripe cannot take it exactly (or it is not positive).</summary>
    public static long? ToMinor(Money money)
    {
        if (!Chargeable.TryGetValue(money.Currency.Value, out var step))
        {
            return null;
        }

        var minor = money.Amount * Scale(money.Currency);
        if (minor <= 0 || minor > MaxMinor || minor != decimal.Truncate(minor))
        {
            return null;
        }

        var whole = (long)minor;
        return whole % step == 0 ? whole : null;
    }

    /// <summary>Stripe's minor units back to the amount, by the currency's exponent.</summary>
    public static Money FromMinor(long amount, CurrencyCode currency) => new(amount / Scale(currency), currency);

    private static decimal Scale(CurrencyCode currency)
    {
        var scale = 1m;
        for (var digits = CurrencyMinorUnits.For(currency); digits > 0; digits--)
        {
            scale *= 10m;
        }

        return scale;
    }
}
