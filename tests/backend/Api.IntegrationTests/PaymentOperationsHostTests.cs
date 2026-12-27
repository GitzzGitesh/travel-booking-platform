using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Integrations.Payments.Mock.Persistence;
using TravelBooking.Modules.Payments.Application;
using TravelBooking.Modules.Payments.Ports;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The payment port as composed by the Api (Phase 3 chunk 2): the provider-neutral operations over the mock provider.
/// There is no payment endpoint and no persisted payment yet; the checkout orchestration drives these later.
/// </summary>
public sealed class PaymentOperationsHostTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Money _total = new(540m, new CurrencyCode("XTS"));

    [Fact]
    public async Task Authorize_capture_and_refund_through_the_composed_host()
    {
        using var scope = Development().Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentOperations>();
        var reference = NewReference();

        var authorized = (await payments.AuthorizeAsync(new AuthorizationDetails(reference, _total, new PaymentMethodToken(MockPaymentMethods.Approved)), Ct))
            .ShouldBeOfType<PaymentOutcome.Authorized>().Payment;
        var captured = await payments.CaptureAsync(new CaptureDetails(reference, authorized.Payment, new OperationKey($"{reference}:capture"), _total), Ct);
        var refunded = await payments.RefundAsync(new RefundDetails(reference, authorized.Payment, new OperationKey($"{Guid.NewGuid():N}:refund"), _total with { Amount = 40m }), Ct);

        captured.ShouldBeOfType<PaymentOutcome.Captured>();
        refunded.ShouldBeOfType<PaymentOutcome.RefundSucceeded>().Refund.Amount.ShouldBe(_total with { Amount = 40m });
        (await payments.ReconcileAsync(reference, null, Ct)).ShouldBeOfType<PaymentOutcome.Captured>().Payment.Refunded.ShouldBe(_total with { Amount = 40m });
    }

    [Fact]
    public async Task F22_a_hold_is_voided_when_the_booking_fails()
    {
        using var scope = Development().Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentOperations>();
        var reference = NewReference();
        var authorized = (await payments.AuthorizeAsync(new AuthorizationDetails(reference, _total, new PaymentMethodToken(MockPaymentMethods.Approved)), Ct))
            .ShouldBeOfType<PaymentOutcome.Authorized>().Payment;

        var voided = await payments.VoidAsync(new VoidDetails(reference, authorized.Payment, new OperationKey($"{reference}:void")), Ct);

        voided.ShouldBeOfType<PaymentOutcome.Voided>();
    }

    [Fact]
    public async Task An_unknown_authorization_is_resolved_by_our_reference_not_re_authorized()
    {
        using var scope = Development().Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentOperations>();
        var held = NewReference();
        var notHeld = NewReference();

        (await payments.AuthorizeAsync(new AuthorizationDetails(held, _total, new PaymentMethodToken(MockPaymentMethods.TimeoutAuthorized)), Ct))
            .ShouldBeOfType<PaymentOutcome.Unknown>();
        (await payments.AuthorizeAsync(new AuthorizationDetails(notHeld, _total, new PaymentMethodToken(MockPaymentMethods.TimeoutNotAuthorized)), Ct))
            .ShouldBeOfType<PaymentOutcome.Unknown>();

        (await payments.ReconcileAsync(held, null, Ct)).ShouldBeOfType<PaymentOutcome.Authorized>();
        (await payments.ReconcileAsync(notHeld, null, Ct)).ShouldBeOfType<PaymentOutcome.NotFound>();
    }

    [Fact]
    public async Task F20_a_decline_holds_nothing()
    {
        using var scope = Development().Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentOperations>();

        var outcome = await payments.AuthorizeAsync(new AuthorizationDetails(NewReference(), _total, new PaymentMethodToken(MockPaymentMethods.Declined)), Ct);

        outcome.ShouldBe(new PaymentOutcome.Declined(PaymentDeclineReason.Generic));
    }

    // PAY-05 (ADR 0039): no production-ready provider exists yet, so the Api refuses to start in Production rather than
    // run without one (or with the mock).
    [Fact]
    public void F69_api_startup_fails_in_production_without_a_payment_provider()
    {
        using var production = factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));

        var exception = Should.Throw<Exception>(() => production.CreateClient());

        exception.ToString().ShouldContain("No payment provider is composed; exactly one production-ready provider is required in Production");
    }

    [Fact]
    public void F69_api_startup_fails_in_production_with_a_provider_that_is_not_production_ready()
    {
        using var production = factory.WithWebHostBuilder(b => b.UseEnvironment("Production")
            .ConfigureTestServices(services => services.AddSingleton<IPaymentProvider>(new NotReadyProvider())));

        var exception = Should.Throw<Exception>(() => production.CreateClient());

        exception.ToString().ShouldContain("Payment provider 'not-ready' is not production-ready");
    }

    // ADR 0032: the mock's state, and anything that could create or read its schema, is never composed in Production.
    [Fact]
    public void Production_composes_neither_the_mock_nor_its_state()
    {
        using var production = factory.WithWebHostBuilder(b => b.UseEnvironmentWithPayments("Production"));

        production.Services.GetServices<IPaymentProvider>().ShouldHaveSingleItem().Id.ShouldBe(ProductionReadyTestPaymentProvider.ProviderId);
        production.Services.GetService<DbContextOptions<MockPaymentsDbContext>>().ShouldBeNull();
        production.Services.GetService<MockPaymentsDbContext>().ShouldBeNull();
    }

    // No database here: the mock keeps its payments in this process (its shared state is SharedMockPaymentStateTests).
    private WebApplicationFactory<Program> Development() => factory.WithWebHostBuilder(b => b.UseEnvironment("Development")
        .UseSetting($"{MockPaymentProviderOptions.SectionName}:State", nameof(MockPaymentState.InProcess)));

    private sealed class NotReadyProvider : IPaymentProvider
    {
        private readonly ProductionReadyTestPaymentProvider _inner = new();

        public string Id => "not-ready";

        public bool SupportsManualCapture => true;

        public Task<Result<PaymentSnapshot, ProviderError>> AuthorizeAsync(AuthorizationDetails details, CancellationToken cancellationToken) => _inner.AuthorizeAsync(details, cancellationToken);

        public Task<Result<PaymentSnapshot, ProviderError>> CaptureAsync(CaptureDetails details, CancellationToken cancellationToken) => _inner.CaptureAsync(details, cancellationToken);

        public Task<Result<PaymentSnapshot, ProviderError>> VoidAsync(VoidDetails details, CancellationToken cancellationToken) => _inner.VoidAsync(details, cancellationToken);

        public Task<Result<PaymentRefund, ProviderError>> RefundAsync(RefundDetails details, CancellationToken cancellationToken) => _inner.RefundAsync(details, cancellationToken);

        public Task<Result<PaymentLookup, ProviderError>> RetrieveAsync(PaymentReference reference, CancellationToken cancellationToken) => _inner.RetrieveAsync(reference, cancellationToken);

        public Task<Result<RefundLookup, ProviderError>> RetrieveRefundAsync(PaymentReference reference, OperationKey key, CancellationToken cancellationToken) => _inner.RetrieveRefundAsync(reference, key, cancellationToken);
    }

    private static PaymentReference NewReference() => new($"pay-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
