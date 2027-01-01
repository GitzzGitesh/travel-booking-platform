using System.Text;

namespace TravelBooking.Modules.Customers.Contracts;

/// <summary>
/// The names on an order's travel documents (ADR 0053): names and passenger types only, never a birth date, gender, contact
/// or document. For Orders, which checks who asks; never logged or stored outside Customers (ADR 0020).
/// </summary>
public interface IOrderTravellerNames
{
    /// <summary>The order's travellers in order position; null when none were given, or once they are anonymised.</summary>
    Task<IReadOnlyList<OrderTravellerName>?> GetNamesAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>Personal data: never printed.</summary>
public sealed record OrderTravellerName(TravellerType Type, string GivenNames, string Surname)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Type = {Type}");
        return true;
    }
}
