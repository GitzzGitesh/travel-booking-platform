namespace TravelBooking.BuildingBlocks;

/// <summary>
/// A decimal amount in one currency (ADR 0010). Arithmetic across currencies throws. Rounding to minor units
/// (<see cref="RoundToMinorUnits"/>) is applied once, when producing a customer- or provider-facing amount.
/// </summary>
public readonly record struct Money(decimal Amount, CurrencyCode Currency)
{
    public static Money operator +(Money left, Money right) =>
        new(left.Amount + right.Amount, SameCurrency(left, right));

    public static Money operator -(Money left, Money right) =>
        new(left.Amount - right.Amount, SameCurrency(left, right));

    /// <summary>
    /// Rounded to the currency's minor units (<see cref="CurrencyMinorUnits"/>: 3 for TND, 0 for JPY, usually 2), half away
    /// from zero (ADR 0010).
    /// </summary>
    public Money RoundToMinorUnits() =>
        new(Math.Round(Amount, CurrencyMinorUnits.For(Currency), MidpointRounding.AwayFromZero), Currency);

    /// <summary>True when the amount has no more decimals than the currency's minor units (a method, so it is never serialized).</summary>
    public bool IsInMinorUnits() => Math.Round(Amount, CurrencyMinorUnits.For(Currency)) == Amount;

    public override string ToString() => $"{Amount} {Currency}";

    private static CurrencyCode SameCurrency(Money left, Money right) =>
        left.Currency == right.Currency
            ? left.Currency
            : throw new InvalidOperationException($"Cannot combine {left.Currency} and {right.Currency} without an explicit FX conversion.");
}
