using Microsoft.EntityFrameworkCore;

namespace AutoClutch.Repo.Core.PostgreSql;

/// <summary>Configures Npgsql for use with the AutoClutch EF Core repository.</summary>
public static class PostgreSqlOptionsExtensions
{
    /// <summary>Configures the context to use PostgreSQL through Npgsql without opening a connection.</summary>
    public static DbContextOptionsBuilder UseAutoClutchPostgreSql(
        this DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return builder.UseNpgsql(connectionString);
    }

    /// <summary>Configures a typed context to use PostgreSQL through Npgsql without opening a connection.</summary>
    public static DbContextOptionsBuilder<TContext> UseAutoClutchPostgreSql<TContext>(
        this DbContextOptionsBuilder<TContext> builder, string connectionString)
        where TContext : DbContext
    {
        UseAutoClutchPostgreSql((DbContextOptionsBuilder)builder, connectionString);
        return builder;
    }
}
