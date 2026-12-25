using System.Data;
using AutoClutch.Repo.Core;
using AutoClutch.Repo.Core.EntityFrameworkCore;
using AutoClutch.Repo.Core.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AutoClutch.Tests;

public sealed class PostgreSqlTests
{
    private const string OfflineConnectionString = "Host=localhost;Database=autoclutch_offline_test;Username=offline_test";

    [Fact]
    public void ConfiguresNpgsqlAndReusesTheEfRepositoryWithoutOpeningAConnection()
    {
        var builder = new DbContextOptionsBuilder<PostgreSqlTestContext>();
        var options = builder.UseAutoClutchPostgreSql(OfflineConnectionString).Options;
        using var db = new PostgreSqlTestContext(options);

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
        var connection = Assert.IsType<NpgsqlConnection>(db.Database.GetDbConnection());
        Assert.Equal("autoclutch_offline_test", connection.Database);
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Contains("ILIKE", db.Products.Where(product => EF.Functions.ILike(product.Name, "foo%"))
            .ToQueryString(), StringComparison.Ordinal);
        Assert.Equal(ConnectionState.Closed, connection.State);
        IRepository<Product, int> repository = new EfCoreRepository<Product, int>(db);
        Assert.IsType<EfCoreRepository<Product, int>>(repository);
    }

    private sealed class PostgreSqlTestContext(DbContextOptions<PostgreSqlTestContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
    }

    private sealed class Product
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }
}
