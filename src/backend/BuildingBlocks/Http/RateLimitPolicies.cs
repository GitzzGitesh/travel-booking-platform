namespace TravelBooking.BuildingBlocks.Http;

/// <summary>
/// Rate-limit policy names shared by the host, which defines the limits, and the modules, which tag their endpoints
/// (security rules: rate-limit search, auth-adjacent and booking endpoints). Every anonymous API endpoint carries one.
/// </summary>
public static class RateLimitPolicies
{
    /// <summary>Anonymous API calls: the default for the <c>/api/v1</c> group.</summary>
    public const string Anonymous = "anonymous";

    /// <summary>
    /// The staff API per address, before authentication: loose enough for an office behind one address. Each signed-in staff
    /// member has their own limit too (<see cref="StaffRequestLimiter"/>); staff sign-in keeps <see cref="Anonymous"/>.
    /// </summary>
    public const string StaffAddresses = "staff-addresses";

    /// <summary>Anonymous calls that reach a paid supplier (search, revalidation): a tighter limit against scraping.</summary>
    public const string SupplierCalls = "supplier-calls";

    /// <summary>
    /// The fare strip, asked for by every results page and mostly answered from a cache: its own budget, so it never uses up
    /// the customer's <see cref="SupplierCalls"/>.
    /// </summary>
    public const string DateFares = "date-fares";

    /// <summary>
    /// Payment provider notifications (webhooks): anonymous, authenticated by the provider's signature. Their own budget, so a
    /// provider's burst never competes with customers for the anonymous one, and a flood is cut before any signature check.
    /// </summary>
    public const string PaymentNotifications = "payment-notifications";
}
