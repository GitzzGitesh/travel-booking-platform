using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Infrastructure;

/// <summary>The Pricing module's own schema (ADR 0002, ADR 0038): no other module reads or writes it.</summary>
internal sealed class PricingDbContext(DbContextOptions<PricingDbContext> options) : DbContext(options)
{
    public const string Schema = "pricing";
    public const string ConnectionStringName = "Pricing";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        var rule = modelBuilder.Entity<PricingRule>();
        rule.ToTable("PricingRules", table =>
        {
            table.HasCheckConstraint("CK_PricingRules_Product", In<PricingProduct>("Product"));
            table.HasCheckConstraint("CK_PricingRules_Cabin", $"[Cabin] IS NULL OR {In<PricingCabin>("Cabin")}");
            table.HasCheckConstraint("CK_PricingRules_Terms", _terms);
        });
        rule.HasKey(r => r.Id);
        rule.Property(r => r.Id).ValueGeneratedNever();
        rule.Property(r => r.Product).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        rule.Property(r => r.CurrencyCode).HasColumnName("Currency").HasMaxLength(3).IsFixedLength().IsUnicode(false);
        rule.Property(r => r.Origin).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        rule.Property(r => r.Destination).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        rule.Property(r => r.Cabin).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        rule.Property(r => r.MarkupPercent).HasPrecision(5, 2);
        rule.Property(r => r.MarkupFixed).HasPrecision(19, 4);
        rule.Property(r => r.ServiceFeePerBooking).HasPrecision(19, 4);
        rule.Property(r => r.ServiceFeePerPassenger).HasPrecision(19, 4);
        rule.Property<byte[]>("RowVersion").IsRowVersion();
        rule.Ignore(r => r.IsActive);
        rule.Ignore(r => r.Scope);
        rule.Ignore(r => r.Terms);
        // One active rule per scope (NULLs compare equal in a SQL Server unique index), so matching never ties.
        rule.HasIndex(r => new { r.Product, r.CurrencyCode, r.Origin, r.Destination, r.Cabin }).IsUnique()
            .HasFilter("[RetiredAt] IS NULL").HasDatabaseName("IX_PricingRules_ActiveScope");
        rule.HasIndex(r => new { r.ActiveSince, r.Id });

        var change = modelBuilder.Entity<PricingChange>();
        change.ToTable("PricingChanges", table =>
        {
            table.HasCheckConstraint("CK_PricingChanges_Status", In<PricingChangeStatus>("Status"));
            table.HasCheckConstraint("CK_PricingChanges_Kind", In<PricingChangeKind>("Kind"));
            table.HasCheckConstraint("CK_PricingChanges_Product", In<PricingProduct>("Product"));
            table.HasCheckConstraint("CK_PricingChanges_Cabin", $"[Cabin] IS NULL OR {In<PricingCabin>("Cabin")}");
            // Terms are null for a retirement only; otherwise within range, as the domain allows.
            table.HasCheckConstraint("CK_PricingChanges_Terms", $"([MarkupPercent] IS NULL AND [MarkupFixed] IS NULL AND [ServiceFeePerBooking] IS NULL AND [ServiceFeePerPassenger] IS NULL) OR ({_terms})");
        });
        change.HasKey(c => c.Id);
        change.Property(c => c.Id).ValueGeneratedNever();
        change.Property(c => c.Kind).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        change.Property(c => c.Product).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        change.Property(c => c.CurrencyCode).HasColumnName("Currency").HasMaxLength(3).IsFixedLength().IsUnicode(false);
        change.Property(c => c.Origin).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        change.Property(c => c.Destination).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        change.Property(c => c.Cabin).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        change.Property(c => c.MarkupPercent).HasPrecision(5, 2);
        change.Property(c => c.MarkupFixed).HasPrecision(19, 4);
        change.Property(c => c.ServiceFeePerBooking).HasPrecision(19, 4);
        change.Property(c => c.ServiceFeePerPassenger).HasPrecision(19, 4);
        change.Property(c => c.Status).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        change.Property(c => c.Reason).HasMaxLength(AuditReasons.MaxLength);
        change.Property(c => c.DecisionReason).HasMaxLength(AuditReasons.MaxLength);
        change.Property(c => c.RequestedBy).HasMaxLength(64).IsUnicode(false);
        change.Property(c => c.RequestedByObjectId).HasMaxLength(128).IsUnicode(false);
        change.Property(c => c.DecidedBy).HasMaxLength(64).IsUnicode(false);
        change.Property(c => c.IdempotencyKey).HasMaxLength(PricingChange.MaxKeyLength).IsUnicode(false);
        change.Property(c => c.RequestFingerprint).HasMaxLength(400).IsUnicode(false);
        change.Property<byte[]>("RowVersion").IsRowVersion();
        change.Ignore(c => c.Scope);
        change.Ignore(c => c.ProposedTerms);
        // One pending change per scope: a second proposal waits for the first decision (F-39).
        change.HasIndex(c => new { c.Product, c.CurrencyCode, c.Origin, c.Destination, c.Cabin }).IsUnique()
            .HasFilter("[Status] = 'Pending'").HasDatabaseName("IX_PricingChanges_PendingScope");
        // Idempotency (non-negotiable 4): one change per requester and key, enforced by the database.
        change.HasIndex(c => new { c.RequestedBy, c.IdempotencyKey }).IsUnique();
        change.HasIndex(c => new { c.Status, c.RequestedAt });

        // ADR 0054: promo codes, and one row per order that used one.
        var promo = modelBuilder.Entity<PromoCode>();
        promo.ToTable("PromoCodes", table =>
        {
            table.HasCheckConstraint("CK_PromoCodes_Status", In<PromoCodeStatus>("Status"));
            table.HasCheckConstraint("CK_PromoCodes_Product", In<PromoProduct>("Product"));
            table.HasCheckConstraint("CK_PromoCodes_Terms",
                "(([Kind] = 'Percent' AND [Value] BETWEEN 0.01 AND 99.99 AND ([MaxDiscount] IS NULL OR [MaxDiscount] > 0)) OR ([Kind] = 'Fixed' AND [Value] > 0 AND [MaxDiscount] IS NULL)) "
                + "AND ([MinimumSpend] IS NULL OR [MinimumSpend] > 0) AND [ValidFrom] < [ValidUntil]");
            table.HasCheckConstraint("CK_PromoCodes_Uses", "[UsesHeld] >= 0 AND [MaxUses] >= 1 AND [MaxUsesPerCustomer] BETWEEN 1 AND [MaxUses]");
        });
        promo.HasKey(c => c.Id);
        promo.Property(c => c.Id).ValueGeneratedNever();
        promo.Property(c => c.Code).HasMaxLength(PromoCode.MaxCodeLength).IsUnicode(false);
        promo.Property(c => c.Product).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        promo.Property(c => c.CurrencyCode).HasColumnName("Currency").HasMaxLength(3).IsFixedLength().IsUnicode(false);
        promo.Property(c => c.Kind).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        promo.Property(c => c.Value).HasPrecision(19, 4);
        promo.Property(c => c.MaxDiscount).HasPrecision(19, 4);
        promo.Property(c => c.MinimumSpend).HasPrecision(19, 4);
        promo.Property(c => c.Listed).HasDefaultValue(false); // ADR 0058: older codes stay private
        promo.Property(c => c.Status).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        promo.Property(c => c.Reason).HasMaxLength(AuditReasons.MaxLength);
        promo.Property(c => c.DecisionReason).HasMaxLength(AuditReasons.MaxLength);
        promo.Property(c => c.ProposedBy).HasMaxLength(64).IsUnicode(false);
        promo.Property(c => c.ProposedByObjectId).HasMaxLength(128).IsUnicode(false);
        promo.Property(c => c.DecidedBy).HasMaxLength(64).IsUnicode(false);
        promo.Property(c => c.RetiredBy).HasMaxLength(64).IsUnicode(false);
        promo.Property(c => c.IdempotencyKey).HasMaxLength(PricingChange.MaxKeyLength).IsUnicode(false);
        promo.Property(c => c.RequestFingerprint).HasMaxLength(400).IsUnicode(false);
        promo.Property<byte[]>("RowVersion").IsRowVersion();
        promo.Ignore(c => c.Terms);
        promo.HasIndex(c => c.Code).IsUnique().HasFilter("[Status] IN ('Proposed', 'Active')").HasDatabaseName("IX_PromoCodes_LiveCode");
        promo.HasIndex(c => new { c.ProposedBy, c.IdempotencyKey }).IsUnique(); // idempotency (non-negotiable 4)
        promo.HasIndex(c => new { c.Status, c.ProposedAt });

        var redemption = modelBuilder.Entity<PromoRedemption>();
        redemption.ToTable("PromoRedemptions", table =>
        {
            table.HasCheckConstraint("CK_PromoRedemptions_Status", In<PromoRedemptionStatus>("Status"));
            table.HasCheckConstraint("CK_PromoRedemptions_Discount", "[DiscountAmount] > 0");
        });
        redemption.HasKey(r => r.Id);
        redemption.Property(r => r.Id).ValueGeneratedNever();
        redemption.Property(r => r.CustomerId).HasMaxLength(128);
        redemption.Property(r => r.DiscountAmount).HasPrecision(19, 4);
        redemption.Property(r => r.CurrencyCode).HasColumnName("Currency").HasMaxLength(3).IsFixedLength().IsUnicode(false);
        redemption.Property(r => r.Status).HasConversion<string>().HasMaxLength(10).IsUnicode(false);
        redemption.Property<byte[]>("RowVersion").IsRowVersion();
        redemption.HasOne<PromoCode>().WithMany().HasForeignKey(r => r.PromoCodeId).OnDelete(DeleteBehavior.Restrict);
        redemption.HasIndex(r => r.OrderId).IsUnique().HasFilter("[Status] <> 'Released'").HasDatabaseName("IX_PromoRedemptions_HeldOrder"); // one use per order
        redemption.HasIndex(r => new { r.PromoCodeId, r.CustomerId, r.Status });

        modelBuilder.AddAuditLog(); // ADR 0038: proposals and decisions, saved with them
    }

    // Terms are never negative and a percent is at most 100 (ADR 0038), whatever writes the row.
    private const string _terms =
        "[MarkupPercent] BETWEEN 0 AND 100 AND [MarkupFixed] >= 0 AND [ServiceFeePerBooking] >= 0 AND [ServiceFeePerPassenger] >= 0";

    // An enum stored as its name: only its names (as OrdersDbContext does).
    private static string In<TEnum>(string column)
        where TEnum : struct, Enum => $"[{column}] IN ({string.Join(", ", Enum.GetNames<TEnum>().Select(name => $"'{name}'"))})";
}

internal sealed class SqlPricingStore(PricingDbContext db) : IPricingStore
{
    public async Task<IReadOnlyList<PricingRule>> FindActiveRulesAsync(
        IReadOnlyCollection<PricingProduct> products, IReadOnlyCollection<string> currencies, CancellationToken cancellationToken) =>
        await db.Set<PricingRule>().AsNoTracking()
            .Where(r => r.RetiredAt == null && products.Contains(r.Product) && currencies.Contains(r.CurrencyCode))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PricingRule>> FindRulesAsync(
        PricingProduct? product, string? currency, (DateTimeOffset ActiveSince, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
        await db.Set<PricingRule>().AsNoTracking()
            .Where(r => r.RetiredAt == null)
            .Where(r => product == null || r.Product == product)
            .Where(r => currency == null || r.CurrencyCode == currency)
            .Where(r => after == null || r.ActiveSince > after.Value.ActiveSince || (r.ActiveSince == after.Value.ActiveSince && r.Id.CompareTo(after.Value.Id) > 0))
            .OrderBy(r => r.ActiveSince).ThenBy(r => r.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public Task<PricingRule?> FindRuleAsync(Guid ruleId, CancellationToken cancellationToken) =>
        db.Set<PricingRule>().SingleOrDefaultAsync(r => r.Id == ruleId, cancellationToken);

    public Task<PricingRule?> FindActiveRuleAsync(PricingRuleScope scope, CancellationToken cancellationToken)
    {
        var (product, currency, origin, destination, cabin) = (scope.Product, scope.Currency.Value, scope.Origin, scope.Destination, scope.Cabin);
        return db.Set<PricingRule>().SingleOrDefaultAsync(
            r => r.RetiredAt == null && r.Product == product && r.CurrencyCode == currency && r.Origin == origin && r.Destination == destination && r.Cabin == cabin,
            cancellationToken);
    }

    public Task<PricingChange?> FindChangeAsync(Guid changeId, CancellationToken cancellationToken) =>
        db.Set<PricingChange>().SingleOrDefaultAsync(c => c.Id == changeId, cancellationToken);

    public Task<PricingChange?> FindPendingChangeAsync(PricingRuleScope scope, CancellationToken cancellationToken)
    {
        var (product, currency, origin, destination, cabin) = (scope.Product, scope.Currency.Value, scope.Origin, scope.Destination, scope.Cabin);
        return db.Set<PricingChange>().SingleOrDefaultAsync(
            c => c.Status == PricingChangeStatus.Pending && c.Product == product && c.CurrencyCode == currency && c.Origin == origin
                && c.Destination == destination && c.Cabin == cabin,
            cancellationToken);
    }

    public Task<PricingChange?> FindChangeByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken) =>
        db.Set<PricingChange>().AsNoTracking().SingleOrDefaultAsync(c => c.RequestedBy == staffId && c.IdempotencyKey == idempotencyKey, cancellationToken);

    public async Task<IReadOnlyList<PricingChange>> FindChangesAsync(
        PricingChangeStatus status, (DateTimeOffset RequestedAt, Guid Id)? before, int limit, CancellationToken cancellationToken) =>
        await db.Set<PricingChange>().AsNoTracking()
            .Where(c => c.Status == status)
            .Where(c => before == null || c.RequestedAt < before.Value.RequestedAt || (c.RequestedAt == before.Value.RequestedAt && c.Id.CompareTo(before.Value.Id) < 0))
            .OrderByDescending(c => c.RequestedAt).ThenByDescending(c => c.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public void Add(PricingRule rule) => db.Set<PricingRule>().Add(rule);

    public void Add(PricingChange change) => db.Set<PricingChange>().Add(change);

    public void Audit(AuditEntry entry) => db.Set<AuditEntry>().Add(entry);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException
            || exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

/// <summary>Lets `dotnet ef migrations add` build the model without a host. It never connects (database rules).</summary>
internal sealed class PricingDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PricingDbContext>
{
    public PricingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PricingDbContext>()
            .UseSqlServer("Server=design-time-only", sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", PricingDbContext.Schema))
            .Options);
}
