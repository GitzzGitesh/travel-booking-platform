namespace TravelBooking.Modules.Customers.Domain;

/// <summary>A price the customer was shown, kept to compare with a later one. Never used to sell or charge anything.</summary>
internal sealed record SeenPrice(decimal Amount, string Currency);

/// <summary>
/// A flight or a hotel room the customer saved from the results (ADR 0062): what it was called, the search that finds it
/// again and the price shown then. It holds no offer: booking it starts with a new search and the server's own price.
/// </summary>
internal sealed class WishlistItem
{
    public const int MaxPerCustomer = 50;
    public const int MaxKeyLength = 200;
    public const int MaxTitleLength = 120;
    public const int MaxDetailLength = 200;
    public const int MaxSearchLength = 300;

    private WishlistItem()
    {
    }

    /// <summary>Chosen by the client, so a retried save changes nothing.</summary>
    public Guid Id { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    /// <summary>Flight or Hotel.</summary>
    public string Product { get; private set; } = string.Empty;

    /// <summary>What makes the flight or room the same one in another search; saved once per customer.</summary>
    public string MatchKey { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    public string Detail { get; private set; } = string.Empty;

    /// <summary>The search as a query string (codes, dates and numbers only).</summary>
    public string Search { get; private set; } = string.Empty;

    public decimal PriceAmount { get; private set; }

    public string PriceCurrency { get; private set; } = string.Empty;

    public DateTimeOffset SavedAt { get; private set; }

    public static WishlistItem For(
        Guid id, string customerId, string product, string matchKey, string title, string detail, string search, SeenPrice price, DateTimeOffset at) => new()
        {
            Id = id,
            CustomerId = customerId,
            Product = product,
            MatchKey = matchKey,
            Title = title,
            Detail = detail,
            Search = search,
            PriceAmount = price.Amount,
            PriceCurrency = price.Currency,
            SavedAt = at,
        };
}

/// <summary>
/// A route and dates whose price the customer watches (ADR 0062), with the lowest price when it was set and the price
/// they wait for. The page compares it with today's price when it is opened; nothing is emailed.
/// </summary>
internal sealed class PriceAlert
{
    public const int MaxPerCustomer = 10;

    private PriceAlert()
    {
    }

    public Guid Id { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    public string Origin { get; private set; } = string.Empty;

    public string Destination { get; private set; } = string.Empty;

    public DateOnly DepartureDate { get; private set; }

    public DateOnly? ReturnDate { get; private set; }

    /// <summary>The lowest price when the alert was set.</summary>
    public decimal StartAmount { get; private set; }

    public decimal TargetAmount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public static PriceAlert For(
        Guid id, string customerId, string origin, string destination, DateOnly departure, DateOnly? back, SeenPrice start, decimal target, DateTimeOffset at) => new()
        {
            Id = id,
            CustomerId = customerId,
            Origin = origin,
            Destination = destination,
            DepartureDate = departure,
            ReturnDate = back,
            StartAmount = start.Amount,
            TargetAmount = target,
            Currency = start.Currency,
            CreatedAt = at,
        };

    /// <summary>A new price to wait for; the route and dates stay.</summary>
    public void WaitFor(decimal target) => TargetAmount = target;
}

/// <summary>
/// One browser the customer is signed in on (ADR 0062). Its random id is in the session cookie, and a session whose
/// device is gone is refused: signing a device out is deleting it. A short name only, never an address or the full user agent.
/// </summary>
internal sealed class SignedInDevice
{
    public const int MaxNameLength = 60;

    private SignedInDevice()
    {
    }

    public Guid Id { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public DateTimeOffset SignedInAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    public static SignedInDevice For(string customerId, string? userAgent, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(),
        CustomerId = customerId,
        Name = NameOf(userAgent),
        SignedInAt = at,
        LastSeenAt = at,
    };

    /// <summary>"Chrome on Windows": the browser and the system only, from fixed words, never the user agent's own text.</summary>
    internal static string NameOf(string? userAgent)
    {
        var agent = userAgent ?? string.Empty;
        // Order matters: Edge, Opera and Samsung say Chrome too, and Chrome says Safari.
        var browser = First(agent, ("Edg", "Edge"), ("OPR", "Opera"), ("SamsungBrowser", "Samsung Internet"), ("Firefox", "Firefox"),
            ("FxiOS", "Firefox"), ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari")) ?? "A browser";
        var system = First(agent, ("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"), ("Mac OS", "Mac"), ("Linux", "Linux"));
        return system is null ? browser : $"{browser} on {system}";
    }

    private static string? First(string agent, params ReadOnlySpan<(string Mark, string Name)> known)
    {
        foreach (var (mark, name) in known)
        {
            if (agent.Contains(mark, StringComparison.Ordinal))
            {
                return name;
            }
        }

        return null;
    }
}

/// <summary>The customer asked us to delete their account (ADR 0062): one open request each, handled by our team.</summary>
internal sealed class AccountDeletionRequest
{
    private AccountDeletionRequest()
    {
    }

    public string CustomerId { get; private set; } = string.Empty;

    public DateTimeOffset RequestedAt { get; private set; }

    public static AccountDeletionRequest For(string customerId, DateTimeOffset at) => new() { CustomerId = customerId, RequestedAt = at };
}

/// <summary>A notice the customer has read, by its key (for example "booking:{order id}:Confirmed").</summary>
internal sealed class ReadNotice
{
    public const int MaxKeyLength = 100;

    private ReadNotice()
    {
    }

    public string CustomerId { get; private set; } = string.Empty;

    public string NoticeKey { get; private set; } = string.Empty;

    public DateTimeOffset ReadAt { get; private set; }

    public static ReadNotice For(string customerId, string key, DateTimeOffset at) => new() { CustomerId = customerId, NoticeKey = key, ReadAt = at };
}
