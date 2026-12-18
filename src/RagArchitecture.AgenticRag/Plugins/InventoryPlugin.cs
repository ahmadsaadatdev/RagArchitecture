using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.SemanticKernel;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Data;

namespace RagArchitecture.AgenticRag.Plugins;

/// <summary>
/// Semantic Kernel plugin over the EF Core (SQLite) operational database.
/// Every query filters Orders by the tenant resolved server-side from ITenantContext;
/// the plugin exposes no tenant parameter to the LLM.
/// </summary>
public sealed class InventoryPlugin
{
    private readonly OperationsDbContext _db;
    private readonly ITenantContext _tenantContext;

    public InventoryPlugin(OperationsDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    [KernelFunction("get_orders")]
    [Description("Look up orders for the current tenant. Optionally filter by customer name or exact order number (e.g. 1001). Returns order status, product, quantity, total and date.")]
    public async Task<string> GetOrdersAsync(
        [Description("Optional customer/company name to filter orders by, e.g. 'Acme Retail'.")] string? customerName = null,
        [Description("Optional exact order number, e.g. '1001'.")] string? orderNumber = null,
        [Description("Maximum number of orders to return (1-20).")] int maxResults = 10,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.TenantId;

        var query = _db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Where(o => o.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            var number = orderNumber.Trim();
            query = query.Where(o => o.OrderNumber == number);
        }
        else if (!string.IsNullOrWhiteSpace(customerName))
        {
            // SQLite LIKE is case-insensitive for ASCII text, keeping the customer match user-friendly.
            var name = customerName.Trim()
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
            var pattern = $"%{name}%";
            query = query.Where(o => o.Customer != null && EF.Functions.Like(o.Customer.Name, pattern, "\\"));
        }

        var orders = await query
            .OrderByDescending(o => o.OrderDate)
            .ThenBy(o => o.OrderNumber)
            .Take(Math.Clamp(maxResults, 1, 20))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (orders.Count == 0)
        {
            return "No orders were found for the current tenant matching that request.";
        }

        return string.Join(
            "\n",
            orders.Select(o =>
                $"Order {o.OrderNumber} — {o.Customer?.Name ?? "Unknown customer"}: {o.Quantity} x {o.Product}, " +
                $"total ${o.TotalAmount:N0}, status {o.Status}, ordered {o.OrderDate:yyyy-MM-dd}."));
    }

    [KernelFunction("get_customers")]
    [Description("List the current tenant's customers with their region, contact email and number of orders.")]
    public async Task<string> GetCustomersAsync(
        [Description("Maximum number of customers to return (1-20).")] int maxResults = 10,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.TenantId;

        var customers = await _db.Customers
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .OrderBy(c => c.Name)
            .Take(Math.Clamp(maxResults, 1, 20))
            .Select(c => new
            {
                c.Name,
                c.Region,
                c.Email,
                OrderCount = c.Orders.Count(o => o.TenantId == tenantId)
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (customers.Count == 0)
        {
            return "No customers were found for the current tenant.";
        }

        return string.Join(
            "\n",
            customers.Select(c => $"Customer {c.Name} — region {c.Region}, email {c.Email}, {c.OrderCount} order(s)."));
    }
}
