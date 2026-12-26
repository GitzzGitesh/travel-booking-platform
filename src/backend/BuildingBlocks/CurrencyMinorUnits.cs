namespace TravelBooking.BuildingBlocks;

/// <summary>
/// The number of minor-unit digits of an ISO 4217 currency (ADR 0010): an explicit table, so rounding never depends on
/// the machine's culture data. Codes not listed have 2 (the ISO default for active currencies).
/// </summary>
public static class CurrencyMinorUnits
{
    private static readonly Dictionary<string, int> _exceptions = new(StringComparer.Ordinal)
    {
        // No minor unit.
        ["BIF"] = 0,
        ["CLP"] = 0,
        ["DJF"] = 0,
        ["GNF"] = 0,
        ["ISK"] = 0,
        ["JPY"] = 0,
        ["KMF"] = 0,
        ["KRW"] = 0,
        ["PYG"] = 0,
        ["RWF"] = 0,
        ["UGX"] = 0,
        ["VND"] = 0,
        ["VUV"] = 0,
        ["XAF"] = 0,
        ["XOF"] = 0,
        ["XPF"] = 0,

        // Three decimals (the Tunisian dinar among them: our home market).
        ["BHD"] = 3,
        ["IQD"] = 3,
        ["JOD"] = 3,
        ["KWD"] = 3,
        ["LYD"] = 3,
        ["OMR"] = 3,
        ["TND"] = 3,

        // Four decimals (units of account).
        ["CLF"] = 4,
        ["UYW"] = 4,
    };

    public static int For(CurrencyCode currency) => _exceptions.GetValueOrDefault(currency.Value, 2);
}
