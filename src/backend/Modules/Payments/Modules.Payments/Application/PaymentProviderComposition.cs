using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TravelBooking.Modules.Payments.Ports;

namespace TravelBooking.Modules.Payments.Application;

/// <summary>Validated at startup; it has no settings of its own.</summary>
internal sealed class PaymentProviderComposition;

/// <summary>
/// Checked at startup, in both hosts (ADR 0006, 0039; PAY-05, F-69). It fails closed:
/// - at most one payment provider is composed (a payment is always handled by the provider that made it);
/// - outside Development and Staging, exactly one, and it is production-ready. A mock, or an adapter not yet verified in
///   its provider's test mode with production access, never takes real payments;
/// - in every environment, the provider supports manual capture: flights are charged on ticket issue (ADR 0036);
/// - the not-found window is at least the provider's minimum;
/// - every notification verifier belongs to the composed provider.
/// </summary>
internal sealed class PaymentProviderCompositionValidator(
    IEnumerable<IPaymentProvider> providers,
    IEnumerable<IPaymentNotifications> notifications,
    IOptions<PaymentReconciliationOptions> reconciliation,
    IHostEnvironment environment)
    : IValidateOptions<PaymentProviderComposition>
{
    public ValidateOptionsResult Validate(string? name, PaymentProviderComposition options)
    {
        var composed = providers.ToList();
        var failures = new List<string>();
        var production = !environment.IsDevelopment() && !environment.IsStaging();
        if (composed.Count > 1)
        {
            failures.Add($"Several payment providers are composed ({string.Join(", ", composed.Select(p => p.Id))}); exactly one is supported.");
        }

        if (production)
        {
            if (composed.Count == 0)
            {
                failures.Add($"No payment provider is composed; exactly one production-ready provider is required in {environment.EnvironmentName}.");
            }

            failures.AddRange(composed
                .Where(p => !p.IsProductionReady)
                .Select(p => $"Payment provider '{p.Id}' is not production-ready, and only production-ready providers run in {environment.EnvironmentName}."));
        }

        // Never a charge before ticketing: a provider that cannot hold an amount is refused until Q19 is answered.
        failures.AddRange(composed
            .Where(p => !p.SupportsManualCapture)
            .Select(p => $"Payment provider '{p.Id}' cannot authorize without capturing; flights are charged on ticket issue (ADR 0036, 0039)."));

        // A "not found" concluded before the provider's lookup has caught up could let a second hold start (ADR 0006).
        failures.AddRange(composed
            .Where(p => reconciliation.Value.NotFoundConclusiveAfter < p.MinimumNotFoundWindow)
            .Select(p => $"{PaymentReconciliationOptions.SectionName}:NotFoundConclusiveAfter must be at least {p.MinimumNotFoundWindow} for payment provider '{p.Id}'."));

        failures.AddRange(notifications
            .Where(n => composed.All(p => p.Id != n.ProviderId))
            .Select(n => $"Payment notifications for '{n.ProviderId}' are composed without that payment provider."));

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
