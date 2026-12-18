using System.ComponentModel;
using Microsoft.SemanticKernel;
using RagArchitecture.AgenticRag.ExternalApis;
using RagArchitecture.Core.Contracts;

namespace RagArchitecture.AgenticRag.Plugins;

/// <summary>
/// Semantic Kernel plugin exposing the shipments REST API as an AI function.
/// The tenant is taken from the server-side ITenantContext and passed to the REST client;
/// it is never a tool parameter that the LLM could forge.
/// </summary>
public sealed class ShipmentsPlugin
{
    private readonly IShipmentApiClient _shipments;
    private readonly ITenantContext _tenantContext;

    public ShipmentsPlugin(IShipmentApiClient shipments, ITenantContext tenantContext)
    {
        _shipments = shipments;
        _tenantContext = tenantContext;
    }

    [KernelFunction("get_shipment")]
    [Description("Get shipment / delivery tracking status for the current tenant's orders via the shipments REST API. Optionally filter by order number or customer name.")]
    public async Task<string> GetShipmentAsync(
        [Description("Optional exact order number, e.g. '1001'.")] string? orderNumber = null,
        [Description("Optional customer/company name, e.g. 'Acme Retail'.")] string? customerName = null,
        CancellationToken cancellationToken = default)
    {
        var tenantId = _tenantContext.TenantId;
        var shipments = await _shipments
            .GetShipmentsAsync(tenantId, orderNumber, customerName, cancellationToken)
            .ConfigureAwait(false);

        if (shipments.Count == 0)
        {
            return "No shipments were found for the current tenant matching that request.";
        }

        return string.Join(
            "\n",
            shipments.Select(s =>
                $"Shipment for order {s.OrderNumber} ({s.CustomerName}): status {s.Status}, carrier {s.Carrier}, " +
                $"tracking {s.TrackingNumber}, estimated delivery {s.EstimatedDelivery ?? "unknown"} — {s.LastUpdate ?? "no update"}."));
    }
}
