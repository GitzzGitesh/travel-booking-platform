namespace TravelBooking.Modules.Customers.Contracts;

/// <summary>
/// Staff search (BO-1): the orders whose travellers have this surname, as our order ids only, never the names. The caller
/// enforces <c>customers.read</c> and never logs the surname. An anonymised traveller is never found.
/// </summary>
public interface ITravellerOrderLookup
{
    /// <summary>Exact surname, compared as the column's collation does (case-insensitive); the most recently changed first.</summary>
    Task<TravellerOrderMatches> FindOrderIdsBySurnameAsync(string surname, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Which of these orders (at most a few hundred: the caller's batch) have a traveller with this surname, compared as
    /// above. For a surname with more orders than <see cref="FindOrderIdsBySurnameAsync"/> returns, so the caller's
    /// other criteria apply first.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindOrderIdsWithSurnameAsync(string surname, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
}

/// <param name="Capped">More orders matched than <c>limit</c>: the caller says the list is not complete.</param>
public sealed record TravellerOrderMatches(IReadOnlyList<Guid> OrderIds, bool Capped);
