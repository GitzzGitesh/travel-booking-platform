using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>ADR 0061: the customer's add-on choices are priced from the supplier's own prices, or refused.</summary>
public sealed class AddOnPricingTests
{
    private static readonly CurrencyCode _currency = new("TND");
    private static readonly PassengerMix _family = new(1, 1, 1); // adult 0, child 1, infant 2
    private static readonly AddOnChoices _none = new([], [], [], false);

    private static readonly FlightAddOns _offered = new(
        [new(0, 0, new SeatMap(null, ["A", "", "B"],
            [
                new(1, [new("A", SeatKind.Standard, true, Tnd(12m)), new("B", SeatKind.Standard, false, null)]),
                new(2, [new("A", SeatKind.ExtraLegroom, true, Tnd(45m), AdultsOnly: true), new("B", SeatKind.Standard, true, Tnd(12m))]),
            ]),
            [new("VGML", "Curry", null, MealDiet.Vegetarian, Tnd(24.5m)), new("MOML", "Chicken", null, MealDiet.NonVegetarian, Tnd(28m))], 3)],
        [new(0, [new("XB05", 5, Tnd(25m)), new("XB10", 10, Tnd(45m))])],
        new TravelInsurance("Insurance", ["Medical"], Tnd(19.5m)));

    [Fact]
    public void Every_section_is_priced_and_insurance_covers_every_traveller()
    {
        var quote = Price(new AddOnChoices(
            [new(0, 0, 0, 2, "A"), new(1, 0, 0, 1, "A")],
            [new(0, 0, 0, "VGML", 2), new(1, 0, 0, "MOML", 1)],
            [new(0, 0, "XB10")],
            Insurance: true));

        quote.ShouldBe(new AddOnQuote(Tnd(57m), Tnd(77m), Tnd(45m), Tnd(58.5m)));
        quote!.Total.ShouldBe(Tnd(237.5m));
    }

    [Fact]
    public void Nothing_chosen_costs_nothing() => Price(_none)!.Total.ShouldBe(Tnd(0m));

    public static TheoryData<string> Refused => [.. _refused.Keys];

    private static readonly Dictionary<string, AddOnChoices> _refused = new()
    {
        ["taken seat"] = _none with { Seats = [new(0, 0, 0, 1, "B")] },
        ["unknown seat"] = _none with { Seats = [new(0, 0, 0, 9, "A")] },
        ["unknown flight"] = _none with { Seats = [new(0, 1, 0, 1, "A")] },
        ["exit row for a child"] = _none with { Seats = [new(1, 0, 0, 2, "A")] },
        ["seat for an infant"] = _none with { Seats = [new(2, 0, 0, 1, "A")] },
        ["one seat for two"] = _none with { Seats = [new(0, 0, 0, 1, "A"), new(1, 0, 0, 1, "A")] },
        ["two seats for one"] = _none with { Seats = [new(0, 0, 0, 1, "A"), new(0, 0, 0, 2, "B")] },
        ["too many meals"] = _none with { Meals = [new(0, 0, 0, "VGML", 2), new(0, 0, 0, "MOML", 2)] },
        ["negative meals"] = _none with { Meals = [new(0, 0, 0, "VGML", -1)] },
        ["overflowing meals"] = _none with { Meals = [new(0, 0, 0, "VGML", int.MaxValue), new(0, 0, 0, "MOML", 1)] },
        ["unknown meal"] = _none with { Meals = [new(0, 0, 0, "XXXX", 1)] },
        ["two bags on one journey"] = _none with { Bags = [new(0, 0, "XB05"), new(0, 0, "XB10")] },
        ["unknown bag"] = _none with { Bags = [new(0, 0, "XB99")] },
        ["unknown traveller"] = _none with { Bags = [new(-1, 0, "XB05")] },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_choice_that_is_not_offered_to_that_traveller_is_refused(string choice) => Price(_refused[choice]).ShouldBeNull();

    [Fact]
    public void Insurance_that_is_not_offered_is_refused() =>
        AddOnPricing.Price(FlightAddOns.None, _none with { Insurance = true }, _family, _currency).ShouldBeNull();

    private static AddOnQuote? Price(AddOnChoices choices) => AddOnPricing.Price(_offered, choices, _family, _currency);

    private static Money Tnd(decimal amount) => new(amount, _currency);
}
