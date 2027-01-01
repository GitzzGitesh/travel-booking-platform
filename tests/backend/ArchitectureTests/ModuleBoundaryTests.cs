using ArchUnitNET.Domain;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Assembly = System.Reflection.Assembly;

namespace TravelBooking.ArchitectureTests;

/// <summary>
/// Module boundary rules from ADR 0002, ADR 0004, and .claude/rules/architecture.md.
/// </summary>
public sealed class ModuleBoundaryTests
{
    // Discovered from the test output directory, not from compiled references, so modules composed only by
    // the Worker and Contracts projects referenced only by other modules are still checked.
    private static readonly Assembly[] _moduleAssemblies = LoadAssemblies("Modules.*.dll");

    private static readonly Assembly[] _moduleInternalAssemblies = _moduleAssemblies
        .Where(a => !IsContracts(a.GetName().Name!))
        .ToArray();

    private static readonly Assembly[] _integrationAssemblies = LoadAssemblies("Integrations.*.dll");

    private static readonly Assembly _buildingBlocks = Assembly.Load("BuildingBlocks");

    private static readonly Architecture _architecture = new ArchLoader()
        .LoadAssemblies([Assembly.Load("Api"), Assembly.Load("Worker"), _buildingBlocks, .. _moduleAssemblies, .. _integrationAssemblies])
        .Build();

    private const string _portsNamespace = @"^TravelBooking\.Modules\.[^.]+\.Ports$";

    // The mock payment provider's own state (ADR 0032).
    private const string _mockPaymentStateNamespace = @"^TravelBooking\.Integrations\.Payments\.Mock\.Persistence(\..+)?$";

    [Fact]
    public void At_least_one_module_is_checked() =>
        _moduleInternalAssemblies.ShouldNotBeEmpty();

    // A module may reference only the framework, BuildingBlocks, and other modules' Contracts. This keeps out other
    // modules' internals, Integrations.* adapters, supplier SDKs, and the hosts.
    [Fact]
    public void Modules_reference_only_the_framework_and_other_modules_contracts()
    {
        var violations = _moduleAssemblies
            .SelectMany(module => module.GetReferencedAssemblies()
                .Select(reference => reference.Name!)
                .Where(name => !IsAllowedModuleReference(name) && !(module.GetName().Name == "Modules.Orders" && IsPdfLibrary(name))) // ADR 0053
                .Select(name => $"{module.GetName().Name} -> {name}"))
            .ToList();

        violations.ShouldBeEmpty();
    }

    // Public exceptions: the static <Module>Module entry point; HTTP *Request types, which the .NET 10 validation
    // source generator only picks up when they are public (ADR 0003 spike); and the provider port with the types in
    // its signatures, in <Module>.Ports, which Integrations.* adapters implement (ADR 0014). Handlers stay internal.
    [Fact]
    public void Module_internals_are_not_public_except_entry_point_request_and_port_types() =>
        ModuleInternalTypes()
            .And().DoNotResideInNamespaceMatching(_portsNamespace)
            // EF Core generates migrations as public classes; they are schema history, not a module API.
            .And().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Infrastructure\.Migrations$")
            .And().DoNotHaveNameEndingWith("Module")
            .And().DoNotHaveNameEndingWith("Request")
            .Should().NotBePublic()
            .Because("other modules may only use a module through its Contracts project (ADR 0002)")
            .Check(_architecture);

    [Fact]
    public void Public_module_entry_points_live_in_the_module_root_namespace() =>
        ModuleInternalTypes()
            .And().HaveNameEndingWith("Module")
            .And().ArePublic()
            .Should().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+$")
            .Because("each module has exactly one entry point, TravelBooking.Modules.<X>.<X>Module")
            .Check(_architecture);

    [Fact]
    public void Public_request_types_live_in_a_module_endpoints_namespace() =>
        ModuleInternalTypes()
            .And().HaveNameEndingWith("Request")
            .And().ArePublic()
            .Should().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Endpoints$")
            .Because("only HTTP request types may be public, and they belong to the module's endpoints")
            .Check(_architecture);

    // Payments trusts the customer id it is given: only Orders, which checks that the customer owns the order, may ask
    // it to authorize a payment (security review, Phase 3 chunk 3; ADR 0015, condition 5).
    [Fact]
    public void Only_orders_authorizes_order_payments() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Payments)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Payments.Contracts.IOrderPayments"))
            .Because("Payments relies on its caller for the order-ownership check")
            .Check(_architecture);

    // Pricing trusts the customer id and the total it is given (ADR 0054; ADR 0015, condition 5).
    [Fact]
    public void Only_orders_reserves_promo_codes() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Pricing)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Pricing.Contracts.IPromoCodes"))
            .Because("Pricing relies on its caller for the order-ownership check and the server-side total")
            .Check(_architecture);

    // Flights books for the customer id it is given, and only Orders books after authorizing the payment for the customer's
    // own order (ADR 0021; ADR 0015, condition 5).
    [Fact]
    public void Only_orders_books_flights() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Flights)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Flights.Contracts.IFlightBookings"))
            .Because("a supplier booking follows an authorized payment for the customer's own order (authorize → book → capture)")
            .Check(_architecture);

    // The same for hotel stays (ADR 0030 §6).
    [Fact]
    public void Only_orders_books_hotels() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Hotels)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Hotels.Contracts.IHotelBookings"))
            .Because("a supplier booking follows an authorized payment for the customer's own order (authorize → book → capture)")
            .Check(_architecture);

    // The travellers' personal data (and decrypted documents) is released only for the supplier booking (ADR 0020, 0021).
    [Fact]
    public void Only_orders_reads_travellers_for_booking() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Customers)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Customers.Contracts.IOrderTravellers"))
            .Because("travellers' personal data leaves the Customers module only for the supplier booking")
            .Check(_architecture);

    // ADR 0053: the travellers' names leave Customers for the order's own travel documents only, and the rendered documents
    // (which carry them) leave Orders only to be attached to the customer's email.
    [Fact]
    public void Only_orders_reads_traveller_names() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Customers)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Customers.Contracts.IOrderTravellerNames"))
            .Because("travellers' names leave the Customers module only for the order's travel documents")
            .Check(_architecture);

    // ADR 0057: likewise the company a receipt is made out to.
    [Fact]
    public void Only_orders_reads_invoice_details() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Customers)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Customers.Contracts.IOrderInvoiceDetails"))
            .Because("invoice details leave the Customers module only for the order's receipt")
            .Check(_architecture);

    [Fact]
    public void Only_notifications_uses_rendered_trip_documents() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Notifications)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Orders.Contracts.ITripDocuments"))
            .Because("it checks no ownership: the customer's own download goes through Orders' endpoint")
            .Check(_architecture);

    // ADR 0053: one place knows the PDF library, so it can be replaced.
    [Fact]
    public void Only_the_orders_document_renderer_uses_the_pdf_library()
    {
        bool UsesPdf(System.Reflection.Assembly assembly) =>
            assembly.GetReferencedAssemblies().Any(r => IsPdfLibrary(r.Name!));

        _moduleAssemblies.Concat(_integrationAssemblies).Append(_buildingBlocks).Append(Assembly.Load("Api")).Append(Assembly.Load("Worker"))
            .Where(UsesPdf).Select(a => a.GetName().Name).ShouldBe(["Modules.Orders"]);

        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.Orders\.Infrastructure\.Documents$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(PdfSharp|MigraDoc)(\..+)?$"))
            .Because("the PDF library stays behind ITripDocumentRenderer (ADR 0053)")
            .Check(_architecture);
    }

    // BO-1: staff search by traveller surname (our order ids only) is the Orders operations search's, which enforces
    // customers.read.
    [Fact]
    public void Only_orders_searches_orders_by_traveller_surname() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Customers)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Customers.Contracts.ITravellerOrderLookup"))
            .Because("a search by personal data is staff-only and checked for customers.read by its one caller")
            .Check(_architecture);

    // BO-1: staff names (PII) reach only staff-facing read models: the operations order timeline, for now.
    [Fact]
    public void Only_orders_reads_staff_names() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Orders|Access)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Access.Contracts.IStaffDirectory"))
            .Because("staff names are PII, shown to staff only, never stored, logged or put in an event")
            .Check(_architecture);

    // The booker's email leaves Customers only for customer notices, read at sending time (ADR 0024).
    [Fact]
    public void Only_notifications_reads_order_contacts() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Notifications|Customers)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Customers.Contracts.IOrderContacts"))
            .Because("the booker's contact leaves the Customers module only for customer notices")
            .Check(_architecture);

    // Customer prices (ADR 0038) are asked for by Flights and Hotels only, where offers are priced; the hosts merely register
    // the module. Orders keeps the price breakdown it is handed and never reprices: of these contracts it uses promo codes
    // only (ADR 0054; Only_orders_reserves_promo_codes).
    [Fact]
    public void Only_flights_and_hotels_price_offers() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Modules\.(Flights|Hotels|Pricing)(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("TravelBooking.Modules.Pricing.Contracts.ICustomerPricing"))
            .Because("an order keeps the price breakdown it was given")
            .Check(_architecture);

    [Fact]
    public void Only_flights_hotels_and_orders_use_the_pricing_contracts()
    {
        var violations = _moduleAssemblies
            .Where(module => module.GetName().Name is not ("Modules.Flights" or "Modules.Hotels" or "Modules.Orders" or "Modules.Pricing" or "Modules.Pricing.Contracts"))
            .Where(module => module.GetReferencedAssemblies().Any(reference => reference.Name == "Modules.Pricing.Contracts"))
            .Select(module => module.GetName().Name)
            .ToList();

        violations.ShouldBeEmpty();
    }

    [Fact]
    public void The_pricing_module_is_checked() =>
        _moduleInternalAssemblies.Select(a => a.GetName().Name).ShouldContain("Modules.Pricing");

    // BuildingBlocks carries EF Core and ASP.NET Core for the outbox, inbox and leases (ADR 0007): keep them out of the
    // supplier adapters and the module Contracts that reference it (architecture review, background batch).
    // One exception (ADR 0032): the mock payment provider keeps its own state in SQL, in its Persistence namespace only.
    [Fact]
    public void Adapters_and_contracts_do_not_use_the_data_or_web_frameworks() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.(Integrations\..+|Modules\.[^.]+\.Contracts)$")
            .And().DoNotResideInNamespaceMatching(_mockPaymentStateNamespace)
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|TravelBooking\.BuildingBlocks\.Background\.Persistence)(\..+)?$"))
            .Because("adapters map supplier models and Contracts describe a module's surface; persistence stays in the modules (ADR 0004, 0007)")
            .Check(_architecture);

    // The mock's state is its own (ADR 0032): no module, host or other adapter reads it.
    [Fact]
    public void Only_the_mock_payment_provider_uses_its_state() =>
        Types().That().DoNotResideInNamespaceMatching(@"^TravelBooking\.Integrations\.Payments\.Mock(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(_mockPaymentStateNamespace))
            .Because("the mock payment provider's schema is private to it, like a supplier's own system (ADR 0032)")
            .Check(_architecture);

    // What other modules see of a module never carries the supplier-facing model (offers, fares, provider references).
    [Fact]
    public void Module_contracts_do_not_expose_provider_port_types() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Contracts$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(_portsNamespace))
            .Because("provider models stay behind the module's own boundary (ADR 0002, 0004)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    [Fact]
    public void Module_domain_code_does_not_depend_on_web_data_or_http_frameworks() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Domain(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|System\.Net\.Http)(\..+)?$"))
            .Because("Domain has no dependencies on ASP.NET Core, EF Core, or HTTP (architecture rules)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    [Fact]
    public void Provider_ports_do_not_depend_on_web_data_or_http_frameworks() =>
        Types().That().ResideInNamespaceMatching(_portsNamespace)
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|System\.Net\.Http)(\..+)?$"))
            .Because("ports describe supplier-agnostic domain operations (ADR 0004)")
            .Check(_architecture);

    // Modules reference the ASP.NET Core shared framework for their endpoints, so keep it out of Application code:
    // Application depends only on Domain, Ports, and BuildingBlocks (architecture rules), never on HTTP or endpoints.
    [Fact]
    public void Module_application_code_does_not_depend_on_web_data_http_or_endpoints() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Application(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|System\.Net\.Http|TravelBooking\.Modules\.[^.]+\.(Endpoints|Infrastructure))(\..+)?$"))
            .Because("Application depends on Domain only, plus BuildingBlocks; Infrastructure implements its ports (architecture rules)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    // Thin endpoints: bind, call one Application handler, map the result. Never EF or persistence directly.
    [Fact]
    public void Module_endpoints_do_not_depend_on_infrastructure_or_ef_core() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Endpoints(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^(Microsoft\.EntityFrameworkCore|TravelBooking\.Modules\.[^.]+\.Infrastructure)(\..+)?$"))
            .Because("endpoints stay thin and never touch persistence (architecture rules)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    [Fact]
    public void Module_domain_code_does_not_depend_on_application_infrastructure_or_endpoints() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.Domain(\..+)?$")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.(Application|Infrastructure|Endpoints)(\..+)?$"))
            .Because("Domain is the innermost layer (architecture rules)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    [Fact]
    public void Provider_ports_do_not_depend_on_application_or_endpoints() =>
        Types().That().ResideInNamespaceMatching(_portsNamespace)
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.[^.]+\.(Application|Endpoints)(\..+)?$"))
            .Because("ports are the stable inner contract that adapters implement (ADR 0014)")
            .Check(_architecture);

    // Supplier wire models stay inside their adapter (ADR 0004): never public, so nothing outside the adapter can use them.
    [Fact]
    public void Supplier_dtos_are_internal_to_their_adapter() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Integrations\.[^.]+\.[^.]+\.Dtos$")
            .Should().NotBePublic()
            .Because("supplier DTOs never leave their Integrations.* project (non-negotiable 2)")
            .WithoutRequiringPositiveResults()
            .Check(_architecture);

    // Supplier HTTP plumbing is for adapters: modules talk to suppliers only through their ports.
    [Fact]
    public void Modules_do_not_use_the_supplier_http_plumbing() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^TravelBooking\.BuildingBlocks\.Providers\.Http$"))
            .Because("HTTP to suppliers belongs in Integrations.* adapters (ADR 0004)")
            .Check(_architecture);

    // The core depends on the ports, never on a concrete supplier (architecture rules).
    [Fact]
    public void Modules_never_depend_on_an_adapter() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Modules\.")
            .Should().NotDependOnAny(Types(true).That().ResideInNamespaceMatching(@"^TravelBooking\.Integrations\."))
            .Because("adapters implement the ports; the core never knows which supplier it talks to (ADR 0004)")
            .Check(_architecture);

    [Fact]
    public void At_least_one_integration_is_checked() =>
        _integrationAssemblies.ShouldNotBeEmpty();

    // An adapter may reference the framework, BuildingBlocks, its supplier's SDK, and the module whose port it
    // implements (Integrations.Flights.* -> Modules.Flights). It must never reference another module (Contracts
    // included), another adapter, or a host (ADR 0004, ADR 0014). A deny-list, so supplier SDKs stay allowed.
    [Fact]
    public void Integrations_reference_only_their_own_modules_port()
    {
        var violations = _integrationAssemblies
            .SelectMany(integration =>
            {
                var name = integration.GetName().Name!;
                var area = name.Split('.')[1];
                return integration.GetReferencedAssemblies()
                    .Select(reference => reference.Name!)
                    .Where(reference =>
                        (reference.StartsWith("Modules.", StringComparison.Ordinal) && reference != $"Modules.{area}")
                        || (reference.StartsWith("Integrations.", StringComparison.Ordinal) && reference != name)
                        || reference is "Api" or "Worker")
                    .Select(reference => $"{name} -> {reference}");
            })
            .ToList();

        violations.ShouldBeEmpty();
    }

    // F-81 (FLT-07, ADR 0040): adapters log only through source-generated [LoggerMessage] methods, never the untyped
    // ILogger extensions (LogWarning(string, params object[])), which take any text, a supplier body included.
    [Fact]
    public void F81_integrations_never_call_untyped_logger_extensions() =>
        Types().That().ResideInNamespaceMatching(@"^TravelBooking\.Integrations\.")
            .Should().NotDependOnAny(Types(true).That().HaveFullName("Microsoft.Extensions.Logging.LoggerExtensions"))
            .Because("supplier free text reaches a log only as RedactedText, through a typed log method (ADR 0040)")
            .Check(_architecture);

    // F-81: a log method in an adapter takes text only as ids and codes it controls; any supplier text is RedactedText,
    // which only the redaction layer makes.
    private static readonly string[] _logTextAllowList = ["providerId", "operation", "paymentReference"];

    [Fact]
    public void F81_supplier_log_methods_take_no_free_text()
    {
        var logMethods = _integrationAssemblies
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes(typeof(Microsoft.Extensions.Logging.LoggerMessageAttribute), inherit: false).Length > 0)
            .ToList();

        logMethods.ShouldNotBeEmpty();
        logMethods
            .SelectMany(m => m.GetParameters().Where(p => p.ParameterType == typeof(string) && !_logTextAllowList.Contains(p.Name)).Select(p => $"{m.DeclaringType!.FullName}.{m.Name}({p.Name})"))
            .ShouldBeEmpty();
    }

    [Fact]
    public void BuildingBlocks_reference_only_the_framework() =>
        _buildingBlocks.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => !IsFrameworkOrBuildingBlocks(name))
            .ShouldBeEmpty();

    private static GivenTypesConjunction ModuleInternalTypes() =>
        Types().That().ResideInAssembly(_moduleInternalAssemblies[0], _moduleInternalAssemblies[1..]);

    private static bool IsPdfLibrary(string name) =>
        name.StartsWith("PdfSharp", StringComparison.Ordinal) || name.StartsWith("MigraDoc", StringComparison.Ordinal);

    private static bool IsAllowedModuleReference(string name) =>
        IsFrameworkOrBuildingBlocks(name)
        || (name.StartsWith("Modules.", StringComparison.Ordinal) && IsContracts(name));

    private static bool IsFrameworkOrBuildingBlocks(string name) =>
        name is "netstandard" or "mscorlib" or "System" or "BuildingBlocks"
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.", StringComparison.Ordinal);

    private static bool IsContracts(string assemblyName) =>
        assemblyName.EndsWith(".Contracts", StringComparison.Ordinal);

    private static Assembly[] LoadAssemblies(string pattern) =>
        Directory.GetFiles(AppContext.BaseDirectory, pattern)
            .Select(path => Assembly.Load(Path.GetFileNameWithoutExtension(path)))
            .ToArray();
}
