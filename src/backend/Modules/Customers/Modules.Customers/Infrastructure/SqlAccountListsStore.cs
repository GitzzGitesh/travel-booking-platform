using Microsoft.EntityFrameworkCore;
using TravelBooking.BuildingBlocks.Persistence;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Domain;

namespace TravelBooking.Modules.Customers.Infrastructure;

internal sealed class SqlAccountListsStore(CustomersDbContext db) : IAccountListsStore
{
    private const int _readNoticesKept = 500;

    public static void Map(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<WishlistItem>();
        item.ToTable("WishlistItems", table => table.HasCheckConstraint("CK_WishlistItems_Product", "[Product] IN ('Flight','Hotel')"));
        item.Property(i => i.Id).ValueGeneratedNever();
        item.Property(i => i.CustomerId).HasMaxLength(64).IsUnicode(false);
        item.Property(i => i.Product).HasMaxLength(10).IsUnicode(false);
        item.Property(i => i.MatchKey).HasMaxLength(WishlistItem.MaxKeyLength);
        item.Property(i => i.Title).HasMaxLength(WishlistItem.MaxTitleLength);
        item.Property(i => i.Detail).HasMaxLength(WishlistItem.MaxDetailLength);
        item.Property(i => i.Search).HasMaxLength(WishlistItem.MaxSearchLength).IsUnicode(false);
        item.Property(i => i.PriceAmount).HasPrecision(19, 4);
        item.Property(i => i.PriceCurrency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        item.HasIndex(i => new { i.CustomerId, i.Product, i.MatchKey }).IsUnique(); // the same flight or room once

        var alert = modelBuilder.Entity<PriceAlert>();
        alert.ToTable("PriceAlerts");
        alert.Property(a => a.Id).ValueGeneratedNever();
        alert.Property(a => a.CustomerId).HasMaxLength(64).IsUnicode(false);
        alert.Property(a => a.Origin).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        alert.Property(a => a.Destination).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        alert.Property(a => a.StartAmount).HasPrecision(19, 4);
        alert.Property(a => a.TargetAmount).HasPrecision(19, 4);
        alert.Property(a => a.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        alert.Property<byte[]>("RowVersion").IsRowVersion();
        // One per route and dates; SQL Server counts two missing returns as equal here, as wanted (no filter).
        alert.HasIndex(a => new { a.CustomerId, a.Origin, a.Destination, a.DepartureDate, a.ReturnDate }).IsUnique().HasFilter(null);

        var device = modelBuilder.Entity<SignedInDevice>();
        device.ToTable("SignedInDevices");
        device.Property(d => d.Id).ValueGeneratedNever();
        device.Property(d => d.CustomerId).HasMaxLength(64).IsUnicode(false);
        device.Property(d => d.Name).HasMaxLength(SignedInDevice.MaxNameLength).IsUnicode(false);
        device.HasIndex(d => new { d.CustomerId, d.SignedInAt });

        var deletion = modelBuilder.Entity<AccountDeletionRequest>();
        deletion.ToTable("AccountDeletionRequests");
        deletion.HasKey(r => r.CustomerId); // one open request each
        deletion.Property(r => r.CustomerId).HasMaxLength(64).IsUnicode(false).ValueGeneratedNever();

        var notice = modelBuilder.Entity<ReadNotice>();
        notice.ToTable("ReadNotices");
        notice.HasKey(n => new { n.CustomerId, n.NoticeKey });
        notice.Property(n => n.CustomerId).HasMaxLength(64).IsUnicode(false);
        notice.Property(n => n.NoticeKey).HasMaxLength(ReadNotice.MaxKeyLength).IsUnicode(false);
    }

    public async Task<IReadOnlyList<WishlistItem>> ListWishlistAsync(string customerId, CancellationToken cancellationToken) =>
        await db.Set<WishlistItem>().AsNoTracking().Where(i => i.CustomerId == customerId)
            .OrderByDescending(i => i.SavedAt).ThenBy(i => i.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PriceAlert>> ListAlertsAsync(string customerId, CancellationToken cancellationToken) =>
        await db.Set<PriceAlert>().AsNoTracking().Where(a => a.CustomerId == customerId)
            .OrderByDescending(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken);

    public Task<PriceAlert?> FindAlertAsync(Guid alertId, CancellationToken cancellationToken) =>
        db.Set<PriceAlert>().SingleOrDefaultAsync(a => a.Id == alertId, cancellationToken);

    public async Task<bool> DeleteWishlistItemAsync(string customerId, Guid itemId, CancellationToken cancellationToken) =>
        await db.Set<WishlistItem>().Where(i => i.Id == itemId && i.CustomerId == customerId).ExecuteDeleteAsync(cancellationToken) > 0;

    public async Task<bool> DeleteAlertAsync(string customerId, Guid alertId, CancellationToken cancellationToken) =>
        await db.Set<PriceAlert>().Where(a => a.Id == alertId && a.CustomerId == customerId).ExecuteDeleteAsync(cancellationToken) > 0;

    // One statement over the customer's travellers, so there is never a moment with two defaults.
    public async Task<bool> SetDefaultTravellerAsync(string customerId, Guid travellerId, CancellationToken cancellationToken) =>
        await db.Set<SavedTraveller>()
            .Where(t => t.CustomerId == customerId && db.Set<SavedTraveller>().Any(mine => mine.Id == travellerId && mine.CustomerId == customerId))
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.IsDefault, t => t.Id == travellerId), cancellationToken) > 0;

    public async Task<IReadOnlyList<string>> ListReadNoticesAsync(string customerId, CancellationToken cancellationToken) =>
        await db.Set<ReadNotice>().AsNoTracking().Where(n => n.CustomerId == customerId)
            .OrderByDescending(n => n.ReadAt).ThenBy(n => n.NoticeKey).Select(n => n.NoticeKey).Take(_readNoticesKept).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SignedInDevice>> ListDevicesAsync(string customerId, DateTimeOffset signedInAfter, CancellationToken cancellationToken) =>
        await db.Set<SignedInDevice>().AsNoTracking().Where(d => d.CustomerId == customerId && d.SignedInAt > signedInAfter)
            .OrderByDescending(d => d.LastSeenAt).ThenBy(d => d.Id).ToListAsync(cancellationToken);

    public Task<SignedInDevice?> FindDeviceAsync(Guid deviceId, CancellationToken cancellationToken) =>
        db.Set<SignedInDevice>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, cancellationToken);

    public Task SeenAsync(Guid deviceId, DateTimeOffset at, CancellationToken cancellationToken) =>
        db.Set<SignedInDevice>().Where(d => d.Id == deviceId).ExecuteUpdateAsync(set => set.SetProperty(d => d.LastSeenAt, at), cancellationToken);

    public async Task<bool> DeleteDeviceAsync(string customerId, Guid deviceId, CancellationToken cancellationToken) =>
        await db.Set<SignedInDevice>().Where(d => d.Id == deviceId && d.CustomerId == customerId).ExecuteDeleteAsync(cancellationToken) > 0;

    public Task DeleteDevicesSignedInBeforeAsync(string customerId, DateTimeOffset before, CancellationToken cancellationToken) =>
        db.Set<SignedInDevice>().Where(d => d.CustomerId == customerId && d.SignedInAt < before).ExecuteDeleteAsync(cancellationToken);

    public Task<AccountDeletionRequest?> FindDeletionRequestAsync(string customerId, CancellationToken cancellationToken) =>
        db.Set<AccountDeletionRequest>().SingleOrDefaultAsync(r => r.CustomerId == customerId, cancellationToken);

    public void Add(object row) => db.Add(row);

    public void Remove(AccountDeletionRequest request) => db.Remove(request);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException || exception.IsDuplicateKey())
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
