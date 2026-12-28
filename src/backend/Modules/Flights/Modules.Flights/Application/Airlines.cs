namespace TravelBooking.Modules.Flights.Application;

/// <summary>
/// Reference data for one airline: its IATA designator and the name the customer sees (CUS-04). Core reference data like
/// <see cref="Airport"/>, not part of the provider port: offers carry codes only. A carrier outside the dataset is shown
/// by its code.
/// </summary>
internal sealed record Airline
{
    public Airline(string code, string name)
    {
        // An IATA airline designator: two upper-case letters or digits, at least one a letter (W6, U2).
        if (code is not { Length: 2 } || !code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) || !code.Any(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException($"'{code}' is not an IATA airline designator.", nameof(code));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Code = code;
        Name = name;
    }

    public string Code { get; }

    public string Name { get; }
}

/// <summary>Looks airlines up by IATA designator. An airline outside the dataset is not an error: it is shown by its code.</summary>
internal interface IAirlineDirectory
{
    Airline? Find(string code);
}
