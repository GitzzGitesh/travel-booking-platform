using System.Reflection;

namespace TravelBooking.ArchitectureTests;

/// <summary>
/// F-128 (ADR 0051): the marketing-consent history is append-only. A record cannot be changed once made (no setter or
/// method outside the type changes it), and the account store can only add one: it has no update or delete for them.
/// </summary>
public sealed class AppendOnlyRecordTests
{
    private static readonly Assembly _customers = Assembly.Load("Modules.Customers");

    private static readonly Type _consent = _customers.GetType("TravelBooking.Modules.Customers.Domain.MarketingConsentRecord", throwOnError: true)!;

    [Fact]
    public void A_marketing_consent_record_has_no_setter_or_instance_method_that_could_change_it()
    {
        var properties = _consent.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var mutators = _consent.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && !m.IsPrivate && m.DeclaringType == _consent)
            .Select(m => m.Name);

        properties.ShouldNotBeEmpty();
        properties.Where(p => p.SetMethod is { IsPrivate: false }).Select(p => p.Name).ShouldBeEmpty();
        mutators.ShouldBeEmpty();
    }

    [Fact]
    public void The_account_store_can_only_add_marketing_consent_records()
    {
        var store = _customers.GetType("TravelBooking.Modules.Customers.Application.ICustomerAccountStore", throwOnError: true)!;

        var writes = store.GetMethods()
            .Where(m => m.GetParameters().Any(p => p.ParameterType == _consent))
            .Select(m => m.Name);

        writes.ShouldBe(["AddConsent"]);
    }
}
