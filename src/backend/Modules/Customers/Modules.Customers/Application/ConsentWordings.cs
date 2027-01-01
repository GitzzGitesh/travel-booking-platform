namespace TravelBooking.Modules.Customers.Application;

/// <summary>A consent text and its version: a decision is recorded against the version, and the server returns both.</summary>
internal sealed record ConsentWording(string Version, string Text);

/// <summary>
/// The current consent wordings (ADR 0051). Drafts until counsel approves them (CQ-2): a new text gets a new version,
/// and an opt-in or a saved traveller sent with an older version is refused (409 <c>consent-wording-outdated</c>), so
/// nobody is recorded as agreeing to a text they were not shown. Withdrawal is always accepted.
/// </summary>
internal static class ConsentWordings
{
    public static readonly ConsentWording MarketingEmail = new(
        "marketing-email-2026-12-draft1",
        "Send me offers and travel news from Ahlan Trips by email. I can withdraw this at any time on my account page.");

    public static readonly ConsentWording SavedTraveller = new(
        "saved-traveller-2026-12-draft1",
        "I confirm that this traveller agrees to Ahlan Trips keeping their name, date of birth and gender on my account to "
        + "fill in my future bookings, or that I may agree for them (for example as their parent or guardian). I can delete "
        + "this traveller at any time.");
}
