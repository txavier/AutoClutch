using Microsoft.EntityFrameworkCore;

namespace AutoClutch.Repo.Core.MongoDB;

/// <summary>Configures the official MongoDB provider for use with the AutoClutch EF Core repository.</summary>
/// <remarks>
/// The provider defaults to <see cref="AutoTransactionBehavior.WhenNeeded"/>: saving changes to multiple
/// root documents uses a transaction and requires a replica set or sharded cluster. Each repository
/// write saves all pending changes in the context. This helper does not change transaction behavior.
/// </remarks>
public static class MongoDbOptionsExtensions
{
    /// <summary>Configures a context to use MongoDB with the specified connection string and database name.</summary>
    public static DbContextOptionsBuilder UseAutoClutchMongoDb(
        this DbContextOptionsBuilder builder, string connectionString, string databaseName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        return builder.UseMongoDB(connectionString, databaseName);
    }

    /// <summary>Configures a typed context to use MongoDB with the specified connection string and database name.</summary>
    public static DbContextOptionsBuilder<TContext> UseAutoClutchMongoDb<TContext>(
        this DbContextOptionsBuilder<TContext> builder, string connectionString, string databaseName)
        where TContext : DbContext
    {
        UseAutoClutchMongoDb((DbContextOptionsBuilder)builder, connectionString, databaseName);
        return builder;
    }
}
