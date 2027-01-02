using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Integrations.Payments.Mock.Persistence;
using TravelBooking.Modules.Payments.Ports;
using TravelBooking.Worker;

namespace TravelBooking.ArchitectureTests;

/// <summary>
/// The Worker host (ADR 0007) is a generic host with no HTTP endpoints. It must build in Development, where every
/// registration is validated at build (as at its startup), and it composes no web-host security: authentication schemes
/// and authorization policies belong to the Api, and ASP.NET's authorization services cannot be built without routing
/// (the cause of the Worker's startup crash).
/// </summary>
public sealed class WorkerCompositionTests
{
    [Fact]
    public void The_worker_host_builds_with_every_registration_validated_and_without_web_security()
    {
        using var host = Worker(Environments.Development); // Development: ValidateOnBuild and ValidateScopes

        host.Services.GetService<IAuthenticationSchemeProvider>().ShouldBeNull();
        host.Services.GetService<IAuthorizationPolicyProvider>().ShouldBeNull();
    }

    // ADR 0038: Flights and Hotels price offers through Pricing, and both are composed in the Worker too.
    [Fact]
    public void The_worker_composes_customer_pricing()
    {
        using var host = Worker(Environments.Development);
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetService<TravelBooking.Modules.Pricing.Contracts.ICustomerPricing>().ShouldNotBeNull();
    }

    // CUS-16: the e-ticket confirmation, recorded in the Worker, reads the booked flights through Flights' query contract.
    [Fact]
    public void The_worker_composes_flight_itineraries_for_notifications()
    {
        using var host = Worker(Environments.Development);
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetService<TravelBooking.Modules.Flights.Contracts.IFlightItineraries>().ShouldNotBeNull();
    }

    // ADR 0053: the Worker attaches the travel documents to the confirmation email.
    [Fact]
    public void The_worker_composes_trip_documents_for_notifications()
    {
        using var host = Worker(Environments.Development);
        using var scope = host.Services.CreateScope();

        scope.ServiceProvider.GetService<TravelBooking.Modules.Orders.Contracts.ITripDocuments>().ShouldNotBeNull();
    }

    [Fact]
    public void Startup_fails_outside_development_without_the_document_issuer()
    {
        using var host = Worker(Environments.Production);

        var exception = Should.Throw<Exception>(() => host.Services.GetRequiredService<IStartupValidator>().Validate());

        exception.ToString().ShouldContain("Orders:TripDocuments:Issuer needs LegalName, Address and Email outside Development.");
    }

    // ADR 0032: in Production the Worker composes neither the mock payment provider nor its state, and never falls back to
    // it: with no production-ready provider configured, it has no payment provider at all, and refuses to start (F-69).
    [Fact]
    public void The_production_worker_composes_neither_the_mock_payment_provider_nor_its_state()
    {
        using var host = Worker(Environments.Production);

        host.Services.GetServices<IPaymentProvider>().ShouldBeEmpty();
        host.Services.GetService<DbContextOptions<MockPaymentsDbContext>>().ShouldBeNull();
        host.Services.GetService<MockPaymentsDbContext>().ShouldBeNull();
    }

    // PAY-05 (ADR 0039): the startup validation (ValidateOnStart) refuses a Production Worker without a payment provider.
    [Fact]
    public void F69_worker_startup_fails_in_production_without_a_payment_provider()
    {
        using var host = Worker(Environments.Production);

        var exception = Should.Throw<Exception>(() => host.Services.GetRequiredService<IStartupValidator>().Validate());

        exception.ToString().ShouldContain("No payment provider is composed; exactly one production-ready provider is required in Production");
    }

    // ADR 0060: the cleanup of handled-message marks asks every outbox first. One missing from this host could let a mark go
    // while its message can still be replayed, so the outboxes are counted here against the contexts that have one.
    [Fact]
    public void The_worker_runs_every_cleanup_and_asks_every_outbox()
    {
        using var host = Worker(Environments.Development);
        using var scope = host.Services.CreateScope();

        var jobs = host.Services.GetServices<BackgroundJobSchedule>().ToList();
        string[] cleanups = [
            "flights.purge-expired-selections", "hotels.purge-expired-selections",
            "orders.purge-processed-messages", "payments.purge-processed-messages", "customers.purge-processed-messages"];
        cleanups.ShouldBeSubsetOf(jobs.Where(job => job.Interval == RowRetention.Interval).Select(job => job.Name));
        jobs.ShouldAllBe(job => scope.ServiceProvider.GetService(job.JobType) != null);

        var outboxes = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name!.StartsWith("Modules.", StringComparison.Ordinal))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsSubclassOf(typeof(DbContext)) && !type.IsAbstract)
            .Count(type => scope.ServiceProvider.GetService(type) is DbContext db && db.Model.FindEntityType(typeof(OutboxMessage)) is not null);
        outboxes.ShouldBe(2); // Orders and Payments
        scope.ServiceProvider.GetServices<IUnfinishedMessages>().Count().ShouldBe(outboxes);
    }

    private static IHost Worker(string environment)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, Args = [] });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Never opened: building the host only validates the registrations (no database is needed).
            ["ConnectionStrings:Flights"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Hotels"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Orders"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Payments"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Customers"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Notifications"] = "Server=unused;Database=unused",
            ["ConnectionStrings:Pricing"] = "Server=unused;Database=unused",
        });
        builder.AddWorkerServices();
        return builder.Build();
    }
}
