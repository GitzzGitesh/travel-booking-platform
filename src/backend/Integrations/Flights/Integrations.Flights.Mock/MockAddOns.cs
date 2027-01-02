using System.Globalization;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Integrations.Flights.Mock;

/// <summary>
/// Deterministic add-ons (ADR 0061): the same flight always has the same seats taken. A 30-row single-aisle aircraft, six
/// meals, four bag weights and one insurance policy. Fictional test data: no airline's or insurer's real terms. A fare that
/// includes the seat or a meal has them at no charge.
/// </summary>
internal static class MockAddOns
{
    private const int _rows = 30;
    private static readonly int[] _exitRows = [12, 13];
    private static readonly string[] _columns = ["A", "B", "C", "", "D", "E", "F"];

    private static readonly (string Code, string Name, string Description, MealDiet Diet, decimal Price)[] _meals =
    [
        ("VGML", "Vegetable rice bowl", "Fresh vegetables and rice with a mild curry dressing", MealDiet.Vegetarian, 24m),
        ("VLML", "Pasta with tomato and aubergine", "Tomato sauce, aubergine, basil and grated cheese", MealDiet.Vegetarian, 22m),
        ("FPML", "Fresh fruit plate", "Sliced seasonal fruit", MealDiet.Vegetarian, 16m),
        ("CHKN", "Crispy chicken with rice", "Fried chicken, yellow rice and pickled vegetables", MealDiet.NonVegetarian, 28m),
        ("SFML", "Grilled salmon", "Salmon fillet with vegetables and lemon", MealDiet.NonVegetarian, 34m),
        ("SWCH", "Turkey and cheese sandwich", "Turkey, cheese, lettuce and tomato in fresh bread", MealDiet.NonVegetarian, 18m),
    ];

    private static readonly (int Kg, decimal Price)[] _bags = [(5, 25m), (10, 45m), (15, 62.5m), (20, 78m)];

    public static FlightAddOns For(FlightOffer offer)
    {
        var currency = offer.TotalPrice.Currency;
        return new FlightAddOns(
            [.. offer.Slices.SelectMany((slice, s) => slice.Segments.Select((flight, f) => new FlightSegmentAddOns(
                s,
                f,
                Seats(flight, offer.Fare.SeatSelection is FareInclusion.Included, currency),
                [.. _meals.Select(m => new MealOption(m.Code, m.Name, m.Description, m.Diet, new Money(offer.Fare.Meal is FareInclusion.Included ? 0m : m.Price, currency)))],
                MealsPerTraveller: offer.Fare.Meal is FareInclusion.Included ? 1 : 3)))],
            [.. offer.Slices.Select((_, s) => new FlightSliceBags(s, [.. _bags.Select(b => new BagOption(
                string.Create(CultureInfo.InvariantCulture, $"XB{b.Kg:D2}"), b.Kg, new Money(b.Price, currency)))]))],
            new TravelInsurance(
                "Travel insurance",
                ["Emergency medical care abroad", "Trip cancelled for illness", "Lost, stolen or delayed baggage", "Flight delayed by more than 6 hours"],
                new Money(19.5m, currency)));
    }

    private static SeatMap Seats(FlightSegment flight, bool included, CurrencyCode currency)
    {
        return new SeatMap("Airbus A320", _columns, [.. Enumerable.Range(1, _rows).Select(row => new SeatRow(row, [.. _columns.Where(c => c.Length > 0).Select(column =>
        {
            var exit = _exitRows.Contains(row);
            var extra = exit || row == 1;
            var standard = included ? 0m : row <= 8 ? 18m : 12m;
            // About a third of the cabin is taken; row 20 never is, so a test always finds a free row.
            var available = row == 20 || MockFlightProvider.StableHash(string.Create(CultureInfo.InvariantCulture, $"{flight.FlightNumber}{flight.DepartureLocal:yyyyMMdd}{row}{column}")) * 7919L % 101 >= 35;
            return new Seat(column, extra ? SeatKind.ExtraLegroom : SeatKind.Standard, available, available ? new Money(extra ? 45m : standard, currency) : null, exit);
        })]))]);
    }
}
