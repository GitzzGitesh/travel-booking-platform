using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Payments.Ports;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// PAY-05 (F-69, ADR 0039): outside Development and Staging the Api refuses to start without exactly one production-ready
/// payment provider, and none exists yet. Tests of OTHER production behaviour compose this stand-in, which never takes a
/// payment (every call fails), so the host can start. Never used in Development or Staging, where the mock is composed.
/// </summary>
internal sealed class ProductionReadyTestPaymentProvider : IPaymentProvider
{
    public const string ProviderId = "production-test";

    public string Id => ProviderId;

    public bool IsProductionReady => true;

    public bool SupportsManualCapture => true;

    public Task<Result<PaymentSnapshot, ProviderError>> AuthorizeAsync(AuthorizationDetails details, CancellationToken cancellationToken) => Refused<PaymentSnapshot>();

    public Task<Result<PaymentSnapshot, ProviderError>> CaptureAsync(CaptureDetails details, CancellationToken cancellationToken) => Refused<PaymentSnapshot>();

    public Task<Result<PaymentSnapshot, ProviderError>> VoidAsync(VoidDetails details, CancellationToken cancellationToken) => Refused<PaymentSnapshot>();

    public Task<Result<PaymentRefund, ProviderError>> RefundAsync(RefundDetails details, CancellationToken cancellationToken) => Refused<PaymentRefund>();

    public Task<Result<PaymentLookup, ProviderError>> RetrieveAsync(PaymentReference reference, CancellationToken cancellationToken) => Refused<PaymentLookup>();

    public Task<Result<RefundLookup, ProviderError>> RetrieveRefundAsync(PaymentReference reference, OperationKey key, CancellationToken cancellationToken) => Refused<RefundLookup>();

    private static Task<Result<T, ProviderError>> Refused<T>()
        where T : notnull =>
        Task.FromResult(Result<T, ProviderError>.Failure(new ProviderError(ProviderErrorKind.InvalidRequest, "A test stand-in: it takes no payments.")));
}

internal static class TestProductionPayments
{
    /// <summary>
    /// Uses <paramref name="environment"/>; outside Development and Staging, also composes the production-ready stand-in
    /// (<see cref="ProductionReadyTestPaymentProvider"/>), so a test about something else can start the host there.
    /// </summary>
    public static IWebHostBuilder UseEnvironmentWithPayments(this IWebHostBuilder builder, string environment)
    {
        builder.UseEnvironment(environment);

        // ADR 0053: outside Development the travel documents need their issuer (synthetic here), or the host refuses to start.
        builder.UseSetting("Orders:TripDocuments:Issuer:LegalName", "Test Issuer");
        builder.UseSetting("Orders:TripDocuments:Issuer:Address", "1 Test Street");
        builder.UseSetting("Orders:TripDocuments:Issuer:Email", "issuer@example.com");
        return environment is "Development" or "Staging"
            ? builder
            : builder.ConfigureTestServices(services => services.AddSingleton<IPaymentProvider, ProductionReadyTestPaymentProvider>());
    }
}
