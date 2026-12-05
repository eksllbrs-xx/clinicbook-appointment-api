using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Data;

/// <summary>
/// EF Core database context. Entity sets and configurations are added feature by feature.
/// </summary>
public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ClinicDbContext).Assembly);
    }
}
