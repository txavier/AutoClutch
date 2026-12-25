using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AutoClutch.Repo.Core.CosmosDb;

/// <summary>Configures the EF Core Cosmos DB for NoSQL provider for use with the AutoClutch EF Core repository.</summary>
/// <remarks>
/// Map the document ID and every partition key component in the EF model. Pass primary key values
/// to the repository in the model's primary key order, including all hierarchical partition components.
/// </remarks>
public static class CosmosDbOptionsExtensions
{
    /// <summary>Configures Cosmos DB for NoSQL without contacting the database.</summary>
    public static DbContextOptionsBuilder UseAutoClutchCosmosDb(
        this DbContextOptionsBuilder builder, string connectionString, string databaseName,
        Action<CosmosDbContextOptionsBuilder>? cosmosOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        return builder.UseCosmos(connectionString, databaseName, cosmosOptionsAction);
    }

    /// <summary>Configures a typed context to use Cosmos DB for NoSQL without contacting the database.</summary>
    public static DbContextOptionsBuilder<TContext> UseAutoClutchCosmosDb<TContext>(
        this DbContextOptionsBuilder<TContext> builder, string connectionString, string databaseName,
        Action<CosmosDbContextOptionsBuilder>? cosmosOptionsAction = null)
        where TContext : DbContext
    {
        UseAutoClutchCosmosDb((DbContextOptionsBuilder)builder, connectionString, databaseName, cosmosOptionsAction);
        return builder;
    }
}
