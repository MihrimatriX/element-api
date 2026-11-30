using System.Net.Http.Json;
using System.Text.Json;
using Element.Shared.Events;

namespace Element.Services.Element.Infrastructure.Inventory;

/// <summary>
/// The body of inventory-service's <c>GET /api/v1/stock</c>: every symbol that has a stock row, and the default
/// stock that every other symbol is at.
/// </summary>
public record InventoryShelf(decimal DefaultStockGrams, IReadOnlyList<StockLevelItem> Items);

/// <summary>HTTP client for inventory-service's read of the whole shelf. The base address comes from <c>Inventory:BaseUrl</c>.</summary>
public class InventoryStockClient
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public InventoryStockClient(HttpClient http)
    {
        _http = http;
    }

    /// <summary>Reads the whole shelf. Throws when inventory-service cannot be reached, answers with an error or sends no list.</summary>
    public async Task<InventoryShelf> GetShelfAsync(CancellationToken ct = default)
    {
        var shelf = await _http.GetFromJsonAsync<InventoryShelf>("api/v1/stock", WebJson, ct);
        if (shelf?.Items is null)
        {
            throw new InvalidOperationException("inventory-service answered GET /api/v1/stock without an items list.");
        }

        return shelf;
    }
}
