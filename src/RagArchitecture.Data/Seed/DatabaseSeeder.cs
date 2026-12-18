using Microsoft.EntityFrameworkCore;
using RagArchitecture.Data.Entities;

namespace RagArchitecture.Data.Seed;

public static class DatabaseSeeder
{
    public static async Task InitializeAsync(OperationsDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await SeedOperationsAsync(db, cancellationToken).ConfigureAwait(false);
    }

    public static async Task SeedOperationsAsync(OperationsDbContext db, CancellationToken cancellationToken = default)
    {
        if (await db.Customers.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var acmeRetail = new Customer
        {
            TenantId = SampleData.AcmeTenantId,
            Name = "Acme Retail",
            Email = "ops@acmeretail.example",
            Region = "EU"
        };
        var northwind = new Customer
        {
            TenantId = SampleData.AcmeTenantId,
            Name = "Northwind Traders",
            Email = "finance@northwind.example",
            Region = "EU"
        };
        var globex = new Customer
        {
            TenantId = SampleData.GlobexTenantId,
            Name = "Globex Corp",
            Email = "it@globex.example",
            Region = "US"
        };

        db.Customers.AddRange(acmeRetail, northwind, globex);

        db.Orders.AddRange(
            new Order
            {
                TenantId = SampleData.AcmeTenantId,
                Customer = acmeRetail,
                OrderNumber = "1001",
                Product = "Helios Database Enterprise License",
                Quantity = 5,
                TotalAmount = 60000m,
                Status = "Paid",
                OrderDate = new DateOnly(2026, 11, 2)
            },
            new Order
            {
                TenantId = SampleData.AcmeTenantId,
                Customer = acmeRetail,
                OrderNumber = "1002",
                Product = "Helios Database Premium Support",
                Quantity = 1,
                TotalAmount = 12000m,
                Status = "Paid",
                OrderDate = new DateOnly(2026, 12, 1)
            },
            new Order
            {
                TenantId = SampleData.AcmeTenantId,
                Customer = northwind,
                OrderNumber = "1003",
                Product = "Aurora Cloud Storage Add-on",
                Quantity = 10,
                TotalAmount = 5000m,
                Status = "Pending",
                OrderDate = new DateOnly(2026, 12, 10)
            },
            new Order
            {
                TenantId = SampleData.GlobexTenantId,
                Customer = globex,
                OrderNumber = "2001",
                Product = "Helios Database Analytics License",
                Quantity = 3,
                TotalAmount = 24000m,
                Status = "Paid",
                OrderDate = new DateOnly(2026, 11, 15)
            },
            new Order
            {
                TenantId = SampleData.GlobexTenantId,
                Customer = globex,
                OrderNumber = "2002",
                Product = "Helios Database Premium Support",
                Quantity = 1,
                TotalAmount = 12000m,
                Status = "Processing",
                OrderDate = new DateOnly(2026, 12, 12)
            });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
