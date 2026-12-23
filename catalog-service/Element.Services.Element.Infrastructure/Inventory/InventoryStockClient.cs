using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;

namespace Element.Services.Element.Infrastructure.Inventory;

/// <summary>
/// Reads the whole shelf from inventory-service (<c>GET /api/v1/stock</c>). The base address comes from
/// <c>Inventory:BaseUrl</c>.
/// </summary>
public sealed class InventoryStockClient(HttpClient http) : IInventoryShelf
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public async Task<StockShelf> ReadAsync(CancellationToken ct)
    {
        var body = await http.GetFromJsonAsync<ShelfBody>("api/v1/stock", WebJson, ct);
        if (body?.Items is null)
        {
            throw new InvalidOperationException("inventory-service answered GET /api/v1/stock without an items list.");
        }

        return new StockShelf(body.DefaultStockGrams, StockLevelTranslator.Translate(body.Items));
    }

    /// <summary>inventory-service's answer: every symbol that has a stock row, and the stock every other symbol is at.</summary>
    private sealed record ShelfBody(decimal DefaultStockGrams, IReadOnlyList<StockLevelItem>? Items);
}
