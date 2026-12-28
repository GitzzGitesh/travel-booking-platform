namespace TravelBooking.Modules.Access.Contracts;

/// <summary>
/// Staff display names for staff-facing read models only (BO-1, back-office plan §3.1): a timeline shows who acted. The
/// name is PII: never log it, store it, or put it in an event, an audit entry or a timeline. Other modules keep the staff id.
/// </summary>
public interface IStaffDirectory
{
    /// <summary>At most <see cref="MaxIds"/> staff ids (our ids, "N" format); a staff member without a known name is left out.</summary>
    Task<IReadOnlyDictionary<string, string>> FindDisplayNamesAsync(IReadOnlyCollection<string> staffIds, CancellationToken cancellationToken);

    public const int MaxIds = 100;
}
