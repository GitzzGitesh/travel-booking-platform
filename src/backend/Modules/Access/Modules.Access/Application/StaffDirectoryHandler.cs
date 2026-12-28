using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Access.Domain;

namespace TravelBooking.Modules.Access.Application;

/// <summary>
/// The staff directory's one change (BO-1): an Administrator sets a staff member's Amadeus sign, with a ticket reference,
/// audited in the same save. The audit entry carries the sign (Internal), never the name or email (PII). Setting the sign
/// a member already has changes nothing and audits nothing.
/// </summary>
internal sealed class StaffDirectoryHandler(IStaffStore store, TimeProvider timeProvider)
{
    public const string SetSignAction = "access.staff.amadeus-sign.set";

    public async Task<Result<StaffMember, StaffDirectoryFailure>> SetAmadeusSignAsync(
        Guid staffId, string? sign, string reason, StaffActor actor, AuditSource source, CancellationToken cancellationToken)
    {
        if (!AuditReasons.IsValid(reason))
        {
            return Result<StaffMember, StaffDirectoryFailure>.Failure(StaffDirectoryFailure.Invalid);
        }

        if (await store.FindAsync(staffId, tracked: true, cancellationToken) is not { } member)
        {
            return Result<StaffMember, StaffDirectoryFailure>.Failure(StaffDirectoryFailure.NotFound);
        }

        var before = member.AmadeusSign;
        var changed = member.SetAmadeusSign(sign);
        if (!changed.IsSuccess)
        {
            return Result<StaffMember, StaffDirectoryFailure>.Failure(changed.Error);
        }

        if (!changed.Value)
        {
            return Result<StaffMember, StaffDirectoryFailure>.Success(member);
        }

        store.Audit(AuditEntry.For(source, timeProvider.GetUtcNow(), actor.Audited, SetSignAction, $"staff:{member.StaffId}",
            $"sign:{before ?? "none"}", $"sign:{member.AmadeusSign ?? "none"}; {reason}"));
        return await store.TrySaveAsync(cancellationToken) switch
        {
            StaffSaveOutcome.Saved => Result<StaffMember, StaffDirectoryFailure>.Success(member),
            StaffSaveOutcome.SignTaken => Result<StaffMember, StaffDirectoryFailure>.Failure(StaffDirectoryFailure.SignTaken),
            _ => Result<StaffMember, StaffDirectoryFailure>.Failure(StaffDirectoryFailure.Conflict),
        };
    }
}
