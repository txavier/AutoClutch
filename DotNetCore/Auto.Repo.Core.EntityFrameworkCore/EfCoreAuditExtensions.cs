using Audit.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace AutoClutch.Repo.Core.EntityFrameworkCore;

/// <summary>Optional Audit.NET integration for EF Core contexts.</summary>
public static class EfCoreAuditExtensions
{
    /// <summary>
    /// Adds Audit.NET's <see cref="AuditSaveChangesInterceptor"/> to the context options. Configure
    /// Audit.NET's data provider (for example Audit.NET's PostgreSQL or file provider) and any
    /// entity inclusion rules globally before saving.
    /// </summary>
    public static DbContextOptionsBuilder AddAutoClutchAuditInterceptor(
        this DbContextOptionsBuilder optionsBuilder,
        AuditSaveChangesInterceptor? interceptor = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        return optionsBuilder.AddInterceptors(interceptor ?? new AuditSaveChangesInterceptor());
    }

    /// <summary>Adds Audit.NET's <see cref="AuditSaveChangesInterceptor"/> to the context options.</summary>
    public static DbContextOptionsBuilder<TContext> AddAutoClutchAuditInterceptor<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        AuditSaveChangesInterceptor? interceptor = null)
        where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)AddAutoClutchAuditInterceptor(
            (DbContextOptionsBuilder)optionsBuilder, interceptor);
}
