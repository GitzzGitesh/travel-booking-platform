using System.Text;

namespace TravelBooking.Modules.Customers.Contracts;

/// <summary>
/// The company an order's receipt is made out to (ADR 0057), only when the customer asked for it. For Orders' documents,
/// which check who asks; never logged or stored outside Customers (ADR 0020).
/// </summary>
public interface IOrderInvoiceDetails
{
    /// <summary>Null when none was given, or once the order's personal data is anonymised.</summary>
    Task<OrderInvoiceDetails?> FindAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>Never printed: a sole trader's details are personal data.</summary>
public sealed record OrderInvoiceDetails(string CompanyName, string TaxId, string Address, string? Region)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("[redacted]");
        return true;
    }
}
