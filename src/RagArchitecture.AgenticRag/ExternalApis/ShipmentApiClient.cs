using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.AgenticRag.Options;

namespace RagArchitecture.AgenticRag.ExternalApis;

/// <summary>A shipment record returned by the (mock or real) REST API.</summary>
public sealed record ShipmentInfo(
    string OrderNumber,
    string CustomerName,
    string Carrier,
    string TrackingNumber,
    string Status,
    string? EstimatedDelivery = null,
    string? LastUpdate = null);

/// <summary>REST-style shipment service contract used by the Shipments plugin.</summary>
public interface IShipmentApiClient
{
    Task<IReadOnlyList<ShipmentInfo>> GetShipmentsAsync(
        string tenantId,
        string? orderNumber,
        string? customerName,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Shipment client used by the Agentic RAG REST plugin.
/// When <see cref="AgenticRagOptions.ShipmentsApiBaseUrl"/> is configured it calls the external REST API
/// (GET {base}/shipments?tenantId=...&amp;orderNumber=...); otherwise it serves deterministic,
/// tenant-scoped mock data. The tenant id always comes from the server-side tenant context.
/// </summary>
public sealed class ShipmentApiClient : IShipmentApiClient
{
    public const string HttpClientName = "Shipments";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AgenticRagOptions _options;
    private readonly ILogger<ShipmentApiClient> _logger;

    public ShipmentApiClient(
        IHttpClientFactory httpClientFactory,
        IOptions<AgenticRagOptions> options,
        ILogger<ShipmentApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ShipmentInfo>> GetShipmentsAsync(
        string tenantId,
        string? orderNumber,
        string? customerName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        if (!string.IsNullOrWhiteSpace(_options.ShipmentsApiBaseUrl))
        {
            return await CallRestApiAsync(tenantId, orderNumber, customerName, cancellationToken).ConfigureAwait(false);
        }

        return MockShipments.Query(tenantId, orderNumber, customerName);
    }

    private async Task<IReadOnlyList<ShipmentInfo>> CallRestApiAsync(
        string tenantId,
        string? orderNumber,
        string? customerName,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        client.BaseAddress ??= new Uri(_options.ShipmentsApiBaseUrl!.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromSeconds(10);

        var query = $"shipments?tenantId={Uri.EscapeDataString(tenantId)}";
        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            query += $"&orderNumber={Uri.EscapeDataString(orderNumber.Trim())}";
        }

        if (!string.IsNullOrWhiteSpace(customerName))
        {
            query += $"&customerName={Uri.EscapeDataString(customerName.Trim())}";
        }

        _logger.LogDebug("Calling shipments REST API: GET {Query}", query);
        var response = await client.GetAsync(query, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var shipments = await response.Content
            .ReadFromJsonAsync<List<ShipmentInfo>>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        return shipments ?? [];
    }
}

/// <summary>Deterministic, tenant-partitioned mock of the shipments REST service.</summary>
internal static class MockShipments
{
    private static readonly IReadOnlyList<(string TenantId, ShipmentInfo Shipment)> Data =
    [
        ("acme", new ShipmentInfo("1001", "Acme Retail", "DHL Express", "DHL-ACME-1001", "In Transit", "2026-12-20", "Departed EU hub")),
        ("acme", new ShipmentInfo("1002", "Acme Retail", "UPS", "UPS-ACME-1002", "Delivered", "2026-12-05", "Signed by A. Retail")),
        ("acme", new ShipmentInfo("1003", "Northwind Traders", "DHL Express", "DHL-ACME-1003", "Processing", "2026-12-22", "Awaiting carrier pickup")),
        ("globex", new ShipmentInfo("2001", "Globex Corp", "FedEx", "FDX-GLBX-2001", "Delivered", "2026-11-20", "Delivered to data center")),
        ("globex", new ShipmentInfo("2002", "Globex Corp", "FedEx", "FDX-GLBX-2002", "Delayed", "2026-12-28", "Held at customs"))
    ];

    public static IReadOnlyList<ShipmentInfo> Query(string tenantId, string? orderNumber, string? customerName)
    {
        IEnumerable<ShipmentInfo> results = Data
            .Where(row => string.Equals(row.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            .Select(row => row.Shipment);

        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            var number = orderNumber.Trim();
            results = results.Where(s => string.Equals(s.OrderNumber, number, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(customerName))
        {
            var name = customerName.Trim();
            results = results.Where(s => s.CustomerName.Contains(name, StringComparison.OrdinalIgnoreCase));
        }

        return results.ToList();
    }
}
