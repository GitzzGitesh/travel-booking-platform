namespace TravelBooking.BuildingBlocks.UnitTests;

/// <summary>ADR 0010: minor units come from an explicit ISO 4217 table; amounts round once, half away from zero.</summary>
public sealed class CurrencyMinorUnitsTests
{
    [Theory]
    [InlineData("JPY", 0)]
    [InlineData("KRW", 0)]
    [InlineData("VND", 0)]
    [InlineData("CLP", 0)]
    [InlineData("ISK", 0)]
    [InlineData("XAF", 0)]
    [InlineData("XOF", 0)]
    [InlineData("XPF", 0)]
    [InlineData("BIF", 0)]
    [InlineData("DJF", 0)]
    [InlineData("GNF", 0)]
    [InlineData("KMF", 0)]
    [InlineData("PYG", 0)]
    [InlineData("RWF", 0)]
    [InlineData("UGX", 0)]
    [InlineData("VUV", 0)]
    [InlineData("TND", 3)]
    [InlineData("KWD", 3)]
    [InlineData("BHD", 3)]
    [InlineData("OMR", 3)]
    [InlineData("JOD", 3)]
    [InlineData("IQD", 3)]
    [InlineData("LYD", 3)]
    [InlineData("CLF", 4)]
    [InlineData("UYW", 4)]
    [InlineData("EUR", 2)]
    [InlineData("USD", 2)]
    [InlineData("GBP", 2)]
    [InlineData("XTS", 2)]
    public void Minor_units_follow_the_iso_table(string code, int expected) =>
        CurrencyMinorUnits.For(new CurrencyCode(code)).ShouldBe(expected);

    [Theory]
    [InlineData("TND", "10.0005", "10.001")]
    [InlineData("TND", "10.0004", "10.000")]
    [InlineData("TND", "-10.0005", "-10.001")]
    [InlineData("JPY", "1500.5", "1501")]
    [InlineData("JPY", "1500.4", "1500")]
    [InlineData("EUR", "2.345", "2.35")]
    [InlineData("EUR", "2.335", "2.34")]
    [InlineData("EUR", "-2.345", "-2.35")]
    [InlineData("CLF", "1.23455", "1.2346")]
    public void Rounding_goes_to_minor_units_half_away_from_zero(string code, string amount, string expected)
    {
        var currency = new CurrencyCode(code);
        var rounded = new Money(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency).RoundToMinorUnits();

        rounded.ShouldBe(new Money(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), currency));
        rounded.IsInMinorUnits().ShouldBeTrue();
    }

    [Theory]
    [InlineData("EUR", "1.23", true)]
    [InlineData("EUR", "1.234", false)]
    [InlineData("TND", "1.234", true)]
    [InlineData("TND", "1.2345", false)]
    [InlineData("JPY", "100", true)]
    [InlineData("JPY", "100.5", false)]
    public void An_amount_is_in_minor_units_only_without_extra_decimals(string code, string amount, bool expected) =>
        new Money(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), new CurrencyCode(code)).IsInMinorUnits().ShouldBe(expected);
}
