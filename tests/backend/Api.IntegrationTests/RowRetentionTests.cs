using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Flights.Infrastructure;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Hotels.Infrastructure;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments.Infrastructure;
using FlightsPurge = TravelBooking.Modules.Flights.Infrastructure.PurgeExpiredSelectionsJob;
using HotelsPurge = TravelBooking.Modules.Hotels.Infrastructure.PurgeExpiredSelectionsJob;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// F-83 (ADR 0060): the hourly cleanup against a real SQL Server. Selections expired for 7 days and processed messages go;
/// what an order uses, and what may still be delivered or replayed, never does.
/// </summary>
public sealed class RowRetentionTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _customer = "test-customer-1";
    private static readonly TimeSpan _old = RowRetention.Period + TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _recent = RowRetention.Period - TimeSpan.FromMinutes(1);

    [Fact]
    public async Task F83_expired_flight_selections_go_after_seven_days_unless_an_order_uses_them()
    {
        var ids = await SelectFlights();
        var (unused, ordered, recent) = (ids[0], ids[1], ids[2]);
        await Order(ordered);
        await ExpireFlight(unused, _old);
        await ExpireFlight(ordered, _old);
        await ExpireFlight(recent, _recent);

        (await Purge<FlightsPurge>()).ShouldBe(1);

        (await FlightsLeft(ids)).ShouldBe([ordered, recent], ignoreOrder: true);
        (await Purge<FlightsPurge>()).ShouldBe(0); // a repeat changes nothing
        (await FlightsLeft(ids)).ShouldBe([ordered, recent], ignoreOrder: true);

        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<FlightsDbContext>().SelectedOffers
            .Where(o => ids.Contains(o.Id) && EF.Property<bool>(o, FlightsDbContext.KeptForOrder)).Select(o => o.Id).ToListAsync(Ct)).ShouldBe([ordered]);
        (await scope.ServiceProvider.GetRequiredService<IFlightItineraries>().GetItineraryAsync(ordered, Ct)).ShouldNotBeNull(); // the trip still shows its flights
    }

    [Fact]
    public async Task F83_expired_hotel_selections_go_after_seven_days_unless_an_order_uses_them()
    {
        var ids = await SelectHotels();
        var (unused, ordered) = (ids[0], ids[1]);
        await Order(ordered);
        await ExpireHotel(unused, _old);
        await ExpireHotel(ordered, _old);

        (await Purge<HotelsPurge>()).ShouldBe(1);

        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<HotelsDbContext>().Selections.Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToListAsync(Ct)).ShouldBe([ordered]);
        (await scope.ServiceProvider.GetRequiredService<IHotelStays>().GetStayAsync(ordered, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task F83_nothing_is_deleted_when_orders_cannot_say_what_it_uses()
    {
        var ids = await SelectFlights();
        await ExpireFlight(ids[0], _old);

        using (var scope = api.Services.CreateScope())
        {
            var job = new FlightsPurge(scope.ServiceProvider.GetRequiredService<FlightsDbContext>(), new Orders(() => throw new TimeoutException("database")), api.Clock);
            await Should.ThrowAsync<TimeoutException>(() => job.RunOnceAsync(Ct));
        }

        (await FlightsLeft(ids)).Count.ShouldBe(3);
        await Purge<FlightsPurge>();
    }

    [Fact]
    public async Task F83_a_selection_renewed_while_the_cleanup_runs_stays()
    {
        var ids = await SelectFlights();
        await ExpireFlight(ids[0], _old);

        using (var scope = api.Services.CreateScope())
        {
            var job = new FlightsPurge(scope.ServiceProvider.GetRequiredService<FlightsDbContext>(), new Orders(() => ExpireFlight(ids[0], -TimeSpan.FromMinutes(30))), api.Clock);
            (await job.RunOnceAsync(Ct)).ShouldBe(0);
        }

        (await FlightsLeft(ids)).Count.ShouldBe(3);
    }

    [Fact]
    public async Task F83_processed_messages_go_in_batches_and_unfinished_ones_stay()
    {
        var old = api.Clock.GetUtcNow() - _old;
        var many = Enumerable.Range(0, (2 * RowRetention.BatchSize) + 5).Select(_ => Message()).ToList();
        var (recent, pending, deadLetter) = (Message(), Message(), Message());
        await AddToOrdersOutbox([.. many, recent, pending, deadLetter]);
        await Mark([.. many.Select(m => m.Id)], processedAt: old);
        await Mark([recent.Id], processedAt: api.Clock.GetUtcNow() - _recent);
        await Mark([deadLetter.Id], failedAt: old);

        // What Payments has handled: a finished message, one long gone from the outbox, and one given up on after Payments had
        // handled it (another handler failed), which staff may replay at any time.
        var gone = Guid.NewGuid();
        await AddToPaymentsInbox(old, many[0].Id, gone, deadLetter.Id, pending.Id);
        await AddToPaymentsInbox(api.Clock.GetUtcNow() - _recent, recent.Id);

        (await Run("payments.purge-processed-messages")).ShouldBeGreaterThanOrEqualTo(2);
        (await Run("orders.purge-processed-messages")).ShouldBeGreaterThanOrEqualTo(many.Count);

        using var scope = api.Services.CreateScope();
        var written = many.Select(m => m.Id).Concat([recent.Id, pending.Id, deadLetter.Id, gone]).ToList();
        (await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>().Where(m => written.Contains(m.Id)).Select(m => m.Id).ToListAsync(Ct))
            .ShouldBe([recent.Id, pending.Id, deadLetter.Id], ignoreOrder: true);
        (await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Set<InboxMessage>().Where(m => written.Contains(m.MessageId)).Select(m => m.MessageId).ToListAsync(Ct))
            .ShouldBe([recent.Id, pending.Id, deadLetter.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task Many_itineraries_and_stays_are_read_at_once_as_one_by_one()
    {
        var flights = await SelectFlights();
        var hotels = await SelectHotels();
        using var scope = api.Services.CreateScope();
        var itineraries = scope.ServiceProvider.GetRequiredService<IFlightItineraries>();
        var stays = scope.ServiceProvider.GetRequiredService<IHotelStays>();

        var foundFlights = await itineraries.GetItinerariesAsync([.. flights, Guid.NewGuid()], Ct);
        var foundStays = await stays.GetStaysAsync([.. hotels, Guid.NewGuid()], Ct);

        foundFlights.Keys.ShouldBe(flights, ignoreOrder: true); // an unknown selection is left out
        foundStays.Keys.ShouldBe(hotels, ignoreOrder: true);
        foreach (var id in flights)
        {
            JsonSerializer.Serialize(foundFlights[id]).ShouldBe(JsonSerializer.Serialize(await itineraries.GetItineraryAsync(id, Ct)));
        }

        foreach (var id in hotels)
        {
            foundStays[id].ShouldBe(await stays.GetStayAsync(id, Ct));
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateOnly Day => DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(40);

    private Task<IReadOnlyList<Guid>> SelectFlights() =>
        Select("flights", new { origin = "LHR", destination = "JFK", departureDate = Day.ToString("yyyy-MM-dd") }, 3);

    private Task<IReadOnlyList<Guid>> SelectHotels() =>
        Select("hotels", new { destination = "PAR", checkIn = Day.ToString("yyyy-MM-dd"), checkOut = Day.AddDays(3).ToString("yyyy-MM-dd"), adults = 2 }, 2);

    private async Task<IReadOnlyList<Guid>> Select(string product, object search, int count)
    {
        using var client = api.CreateClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/{product}/searches", search, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var found = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var selected = new List<Guid>();
        foreach (var offer in found.GetProperty("offers").EnumerateArray().Take(count))
        {
            using var select = await client.PostAsJsonAsync($"/api/v1/{product}/selected-offers",
                new { searchId = found.GetProperty("searchId").GetGuid(), offerId = offer.GetProperty("offerId").GetGuid() }, Ct);
            selected.Add((await select.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("selectedOfferId").GetGuid());
        }

        selected.Count.ShouldBe(count);
        return selected;
    }

    private async Task Order(Guid selection)
    {
        using var scope = api.Services.CreateScope();
        var now = api.Clock.GetUtcNow();
        var order = Modules.Orders.Domain.Order.CreateForFlight(_customer, $"order-{Guid.NewGuid():N}", selection,
            ItemPrice.WithoutCharges(new Money(540m, new CurrencyCode("XTS"))), now.AddMinutes(30), null, new TransitionContext(now, CreateOrderHandler.Actor(_customer), "test-trace"));
        (await scope.ServiceProvider.GetRequiredService<IOrderStore>().TryAddAsync(order, Ct)).ShouldBeTrue();
    }

    private async Task ExpireFlight(Guid id, TimeSpan ago)
    {
        using var scope = api.Services.CreateScope();
        var at = api.Clock.GetUtcNow() - ago;
        await scope.ServiceProvider.GetRequiredService<FlightsDbContext>().SelectedOffers.Where(o => o.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.OfferExpiresAt, at), Ct);
    }

    private async Task ExpireHotel(Guid id, TimeSpan ago)
    {
        using var scope = api.Services.CreateScope();
        var at = api.Clock.GetUtcNow() - ago;
        await scope.ServiceProvider.GetRequiredService<HotelsDbContext>().Selections.Where(s => s.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.OfferExpiresAt, at), Ct);
    }

    private async Task<List<Guid>> FlightsLeft(IReadOnlyList<Guid> ids)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FlightsDbContext>().SelectedOffers.Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToListAsync(Ct);
    }

    private async Task<int> Purge<TJob>()
        where TJob : IBackgroundJob
    {
        using var scope = api.Services.CreateScope();
        return await ActivatorUtilities.CreateInstance<TJob>(scope.ServiceProvider).RunOnceAsync(Ct);
    }

    private async Task<int> Run(string job)
    {
        using var scope = api.Services.CreateScope();
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        return await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }

    private OutboxMessage Message() => OutboxMessage.From(new RetentionTestEvent(Guid.NewGuid(), api.Clock.GetUtcNow()), "test-trace");

    private async Task AddToOrdersOutbox(IEnumerable<OutboxMessage> messages)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        db.Set<OutboxMessage>().AddRange(messages);
        await db.SaveChangesAsync(Ct);
    }

    private async Task Mark(IReadOnlyList<Guid> ids, DateTimeOffset? processedAt = null, DateTimeOffset? failedAt = null)
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>().Where(m => ids.Contains(m.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.ProcessedAt, processedAt).SetProperty(m => m.FailedAt, failedAt), Ct);
    }

    private async Task AddToPaymentsInbox(DateTimeOffset at, params Guid[] ids)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        db.Set<InboxMessage>().AddRange(ids.Select(id => InboxMessage.For(id, "test-handler", at)));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Orders, answering that it uses nothing after doing something first.</summary>
    private sealed class Orders(Func<Task> first) : IOrderedSelections
    {
        public async Task<IReadOnlyList<Guid>> FindOrderedAsync(IReadOnlyCollection<Guid> selectionIds, CancellationToken cancellationToken)
        {
            await first();
            return [];
        }
    }

    [IntegrationEventName("tests.RetentionTestEvent")]
    private sealed record RetentionTestEvent(Guid EventId, DateTimeOffset OccurredAt) : IIntegrationEvent;
}
