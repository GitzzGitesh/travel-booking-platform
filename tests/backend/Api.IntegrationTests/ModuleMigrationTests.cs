using Microsoft.EntityFrameworkCore;
using TravelBooking.Modules.Access.Infrastructure;
using TravelBooking.Modules.Customers.Infrastructure;
using TravelBooking.Modules.Orders.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// BO-1: the Access, Customers and Orders models are fully covered by their migrations (no database: the design-time
/// contexts never connect). The SqlApiFactory classes apply the same migrations to a real SQL Server.
/// </summary>
public sealed class ModuleMigrationTests
{
    [Fact]
    public void Access_customers_and_orders_have_no_model_changes_outside_a_migration()
    {
        using var access = new AccessDbContextDesignTimeFactory().CreateDbContext([]);
        using var customers = new CustomersDbContextDesignTimeFactory().CreateDbContext([]);
        using var orders = new OrdersDbContextDesignTimeFactory().CreateDbContext([]);

        access.Database.HasPendingModelChanges().ShouldBeFalse("the Access model has changes that are not in a migration");
        customers.Database.HasPendingModelChanges().ShouldBeFalse("the Customers model has changes that are not in a migration");
        orders.Database.HasPendingModelChanges().ShouldBeFalse("the Orders model has changes that are not in a migration");
    }
}
