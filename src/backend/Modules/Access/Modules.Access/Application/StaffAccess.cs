using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Access.Domain;

namespace TravelBooking.Modules.Access.Application;

/// <summary>
/// The roles: named bundles of permissions (ADR 0008). Code checks permissions, never role names. A role is granted
/// only through <see cref="AccessOptions.RoleAssignments"/> for now (ADR 0022); managed grants, with maker-checker and
/// audit, come with the access administration screens.
/// </summary>
internal static class StaffRoles
{
    /// <summary>Bookings and payments operations: queues, timelines, settling reviews by lookup, and finding orders by traveller surname (BO-1).</summary>
    public const string Operations = "Operations";

    /// <summary>Privacy and legal: legal holds on personal data (Q9).</summary>
    public const string Privacy = "Privacy";

    /// <summary>Legal: approves the release of legal holds (ADR 0026), separate from the Privacy staff who request it.</summary>
    public const string Legal = "Legal";

    /// <summary>Finance: approves refunds (ADR 0027), separate from the operations staff who propose them.</summary>
    public const string Finance = "Finance";

    /// <summary>Commercial: proposes markup and service-fee changes (ADR 0038), approved by Finance.</summary>
    public const string Commercial = "Commercial";

    public const string Administrator = "Administrator";

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Permissions { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        [Operations] =
        [
            StaffPermissions.OrdersRead, StaffPermissions.BookingsReviewResolve, StaffPermissions.PaymentsRead, StaffPermissions.PaymentsReviewResolve,
            StaffPermissions.RefundsRequest, StaffPermissions.OutboxRead, StaffPermissions.OutboxReplay, StaffPermissions.CustomersRead,
        ],
        [Privacy] = [StaffPermissions.OrdersRead, StaffPermissions.PersonalDataLegalHold],
        [Legal] = [StaffPermissions.OrdersRead, StaffPermissions.PersonalDataLegalHoldApprove],
        [Finance] =
        [
            StaffPermissions.OrdersRead, StaffPermissions.PaymentsRead, StaffPermissions.RefundsApprove, StaffPermissions.PricingRead, StaffPermissions.PricingApprove,
        ],
        [Commercial] = [StaffPermissions.PricingRead, StaffPermissions.PricingPropose],
        [Administrator] = StaffPermissions.All,
    };

    public static IReadOnlyList<string> PermissionsOf(IEnumerable<string> roles) =>
        [.. roles.Where(Permissions.ContainsKey).SelectMany(role => Permissions[role]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}

/// <summary>
/// <c>Access</c>: which staff accounts (by the workforce tenant's object id, not a secret) hold which roles, per
/// environment. Nobody holds any role by default: an unassigned staff member signs in but may do nothing (403).
/// </summary>
internal sealed class AccessOptions
{
    public const string SectionName = "Access";

    public List<RoleAssignment> RoleAssignments { get; set; } = [];

    public bool IsValid() =>
        RoleAssignments.All(a => StaffMember.IsValidIdentity("issuer", a.ObjectId) && a.Roles.Count > 0 && a.Roles.All(StaffRoles.Permissions.ContainsKey))
        && RoleAssignments.Select(a => a.ObjectId).Distinct(StringComparer.Ordinal).Count() == RoleAssignments.Count;

    public IReadOnlyList<string> PermissionsFor(string objectId) =>
        StaffRoles.PermissionsOf(RoleAssignments.Where(a => string.Equals(a.ObjectId, objectId, StringComparison.Ordinal)).SelectMany(a => a.Roles));
}

internal sealed class RoleAssignment
{
    public string ObjectId { get; set; } = string.Empty;

    public List<string> Roles { get; set; } = [];
}

internal enum StaffSaveOutcome
{
    Saved,

    /// <summary>Changed at the same time (rowversion): nothing was saved.</summary>
    Conflict,

    /// <summary>The Amadeus sign is held by another staff member (the filtered unique index).</summary>
    SignTaken,
}

internal interface IStaffStore
{
    Task<StaffMember?> FindByIdentityAsync(string issuer, string objectId, CancellationToken cancellationToken);

    /// <summary>The staff member by internal id; tracked for a change, otherwise read-only.</summary>
    Task<StaffMember?> FindAsync(Guid id, bool tracked, CancellationToken cancellationToken);

    /// <summary>The directory, oldest first by (CreatedAt, Id), after <paramref name="after"/> (the cursor).</summary>
    Task<IReadOnlyList<StaffMember>> ListAsync((DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken);

    /// <summary>Adds the member; false if this account was added at the same time (unique constraint).</summary>
    Task<bool> TryAddAsync(StaffMember member, CancellationToken cancellationToken);

    /// <summary>Saves a changed member read without tracking; false on a concurrent change (last writer wins elsewhere).</summary>
    Task<bool> TryUpdateAsync(StaffMember member, CancellationToken cancellationToken);

    /// <summary>Adds an audit entry, saved atomically with the next <see cref="TrySaveAsync"/>.</summary>
    void Audit(AuditEntry entry);

    Task<StaffSaveOutcome> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Maps a validated workforce account to its internal staff id, creating it on first sign-in (safe under concurrency).
/// With a profile (the sign-in's name and email claims), it is recorded when it changed: best effort, so a concurrent
/// change is ignored and a sign-in never fails because of it.
/// </summary>
internal sealed class StaffAccounts(IStaffStore store, TimeProvider timeProvider)
{
    public async Task<string?> ResolveAsync(string? issuer, string? objectId, StaffProfile? profile, CancellationToken cancellationToken)
    {
        if (!StaffMember.IsValidIdentity(issuer, objectId))
        {
            return null;
        }

        if (await store.FindByIdentityAsync(issuer!, objectId!, cancellationToken) is { } existing)
        {
            if (profile is not null && existing.UpdateProfile(profile, timeProvider.GetUtcNow()))
            {
                await store.TryUpdateAsync(existing, cancellationToken); // a concurrent change wins; the next sign-in records it
            }

            return existing.StaffId;
        }

        var member = StaffMember.For(issuer!, objectId!, timeProvider.GetUtcNow());
        if (profile is not null)
        {
            member.UpdateProfile(profile, timeProvider.GetUtcNow());
        }

        if (await store.TryAddAsync(member, cancellationToken))
        {
            return member.StaffId;
        }

        return (await store.FindByIdentityAsync(issuer!, objectId!, cancellationToken))?.StaffId
            ?? throw new InvalidOperationException("A staff insert conflicted, but no staff member has this identity.");
    }
}
