using System.Text;
using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Payments.Contracts;

/// <summary>
/// What other modules may ask of Payments (ADR 0002: Contracts only). Orders uses it to authorize the order's total
/// before any supplier booking (ADR 0005: authorize → book → capture). Provider types never cross this boundary.
/// Payments trusts the caller's <c>CustomerId</c>: the caller checks that the customer owns the order.
/// </summary>
public interface IOrderPayments
{
    /// <summary>
    /// Authorizes (manual capture) the order's server-side total, as one payment attempt identified by the order and our
    /// idempotency key. Repeating the same request returns the same attempt: an attempt whose outcome was unknown is looked
    /// up with the provider, never authorized again. A declined or failed attempt is final; the customer retries with a
    /// new key (a new attempt). The payment-method token is never stored, so a repeat with another token returns the
    /// original attempt (no second effect) rather than a conflict.
    /// </summary>
    Task<Result<OrderPaymentResult, OrderPaymentFailure>> AuthorizeAsync(OrderPaymentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The attempt already made for this order with this key, brought up to date (an open attempt is looked up with the
    /// provider, never authorized again); null if there is none for this customer. Lets a caller finish an attempt
    /// before anything else about the order changes.
    /// </summary>
    Task<OrderPaymentResult?> ResumeAsync(Guid orderId, string customerId, string idempotencyKey, string? correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// The order's live payment attempt (one that holds, or may hold, funds) as stored, without asking the provider; null
    /// if there is none. A query (ADR 0002): Orders never abandons an order while one exists.
    /// </summary>
    Task<LiveOrderPayment?> FindLiveAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// What of the order's payment can still be refunded (ADR 0027): the captured amount and the refunds already made or
    /// under way (any not failed). Null when nothing was captured. A query, from what is stored.
    /// </summary>
    Task<OrderPaymentBalance?> FindRefundableAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <param name="Refunded">Refunds succeeded, pending or not yet known: only failed refunds are excluded.</param>
public sealed record OrderPaymentBalance(Guid PaymentId, BuildingBlocks.Money Captured, BuildingBlocks.Money Refunded)
{
    public BuildingBlocks.Money Refundable => Captured - Refunded;
}

/// <param name="Status">Authorized or ActionRequired (releasable), Pending (an outcome or a void still unknown), or ManualReview.</param>
/// <param name="ReleaseRequested">Orders already asked for the hold to be released.</param>
public sealed record LiveOrderPayment(Guid PaymentId, OrderPaymentStatus Status, bool ReleaseRequested);

/// <param name="PaymentMethodToken">The provider's opaque token from its hosted card fields; never card data.</param>
public sealed record OrderPaymentRequest(Guid OrderId, string CustomerId, string IdempotencyKey, Money Amount, string PaymentMethodToken, string? CorrelationId = null)
{
    // Never printed: a card number pasted into the token field must not reach a log.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"OrderId = {OrderId}, IdempotencyKey = {IdempotencyKey}, Amount = {Amount}, PaymentMethodToken = [redacted], CorrelationId = {CorrelationId}");
        return true;
    }
}

/// <param name="PaymentId">Our payment attempt id: the authorization reference Orders records (ADR 0005).</param>
/// <param name="Amount">The amount this attempt authorizes (or tried to).</param>
/// <param name="CustomerAction">What the customer's browser needs for a challenge (SCA); only for the order's owner.</param>
/// <remarks>
/// A decline carries no reason: why a card was refused stays in Payments (the attempt and its history, for operations),
/// so it never reaches a customer response (generic declines, security rules: no help for card testing).
/// </remarks>
public sealed record OrderPaymentResult(Guid PaymentId, OrderPaymentStatus Status, Money Amount, string? CustomerAction = null)
{
    // Never printed: the customer action is a live client secret.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"PaymentId = {PaymentId}, Status = {Status}, Amount = {Amount}, CustomerAction = {(CustomerAction is null ? "null" : "[redacted]")}");
        return true;
    }
}

public enum OrderPaymentStatus
{
    /// <summary>The total is held: the booking may start.</summary>
    Authorized,

    /// <summary>The customer must complete a challenge; repeat the request with the same key afterwards.</summary>
    ActionRequired,

    /// <summary>Refused by the card issuer or provider; nothing held. Another attempt needs a new key.</summary>
    Declined,

    /// <summary>The outcome is not known yet (a timeout): repeat the request with the same key later. Never book on it.</summary>
    Pending,

    /// <summary>Nothing is held (cancelled, expired, or confirmed absent after the provider's consistency window).</summary>
    Failed,

    /// <summary>The provider reported something other than what was asked: a person must look at it.</summary>
    ManualReview,
}

public enum OrderPaymentFailure
{
    /// <summary>The key was already used for this order with another amount or customer.</summary>
    IdempotencyKeyReused,

    /// <summary>The token is not a usable provider token (for example, it looks like a card number).</summary>
    InvalidPaymentMethod,

    /// <summary>
    /// Another attempt for this order (another key) may still hold funds: it must be completed with its own key, or
    /// found to hold nothing, before a new one starts (F-32).
    /// </summary>
    PaymentInProgress,

    /// <summary>
    /// Too many payment attempts for this order, or by this customer recently (Payments:AttemptLimits): no new attempt
    /// starts. A guardrail against card testing; the limits themselves are a fraud-policy setting (Q10).
    /// </summary>
    AttemptLimitReached,

    /// <summary>
    /// The provider cannot charge this currency, or this exact amount (F-29, ADR 0039): it is never rounded. No attempt
    /// started, nothing is held, and no attempt limit is used.
    /// </summary>
    PaymentNotAvailable,

    InvalidRequest,
}
