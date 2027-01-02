namespace TravelBooking.Modules.Orders.Contracts;

/// <summary>
/// Which selections an order uses (a query, ADR 0002): Flights and Hotels ask before deleting expired ones (ADR 0060),
/// since an order keeps only its selection's id and reads what was booked from it.
/// </summary>
public interface IOrderedSelections
{
    /// <summary>Those of <paramref name="selectionIds"/> that any order item holds, whatever the order's state.</summary>
    Task<IReadOnlyList<Guid>> FindOrderedAsync(IReadOnlyCollection<Guid> selectionIds, CancellationToken cancellationToken);
}
