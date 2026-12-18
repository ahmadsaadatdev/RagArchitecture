using Microsoft.EntityFrameworkCore;
using RagArchitecture.Data.Entities;

namespace RagArchitecture.Data;

/// <summary>
/// EF Core (SQLite) operational database used by the Agentic RAG SQL plugin.
/// TenantId is stored on every row and every plugin query filters on the server-resolved tenant.
/// </summary>
public sealed class OperationsDbContext(DbContextOptions<OperationsDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.ToTable("Customers");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(c => c.Name).HasMaxLength(200).IsRequired();
            entity.Property(c => c.Email).HasMaxLength(256).IsRequired();
            entity.Property(c => c.Region).HasMaxLength(64).IsRequired();
            entity.HasIndex(c => new { c.TenantId, c.Name });
            entity.HasMany(c => c.Orders)
                .WithOne(o => o.Customer)
                .HasForeignKey(o => o.CustomerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders");
            entity.HasKey(o => o.Id);
            entity.Property(o => o.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(o => o.OrderNumber).HasMaxLength(32).IsRequired();
            entity.Property(o => o.Product).HasMaxLength(200).IsRequired();
            entity.Property(o => o.Status).HasMaxLength(32).IsRequired();
            entity.HasIndex(o => new { o.TenantId, o.OrderNumber }).IsUnique();
        });
    }
}
