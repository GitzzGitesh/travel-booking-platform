using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TravelBooking.BuildingBlocks.Persistence;

/// <summary>Recognises the unique constraints that make commands idempotent: the row exists, so this is a repeat or a race.</summary>
public static class DuplicateKey
{
    /// <summary>Whether SQL Server refused the save for a duplicate key: a unique index (2601), or a primary key or unique constraint (2627).</summary>
    public static bool IsDuplicateKey(this DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}
