using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Infrastructure.Caching;
using Element.Services.Element.Infrastructure.Messaging;
using Element.Services.Element.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.Element.Infrastructure;

/// <summary>Puts the use cases and queries of the catalogue together with the adapters that serve their ports.</summary>
public static class CatalogueServices
{
    /// <summary>
    /// Registers everything but the DbContext, the message bus, the <c>Spread</c> and the copy of the whole shelf
    /// (<see cref="CopyStockShelf"/> with its port), which depend on configuration and are registered by the host.
    /// </summary>
    public static IServiceCollection AddCatalogue(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Random.Shared);
        services.AddSingleton(ElementSeed.Anchors());

        services.AddScoped<IElementStore, EfElementStore>();
        services.AddScoped<ITradeBook, EfTradeBook>();
        services.AddScoped<IPriceLedger, PriceLedger>();
        services.AddScoped<EfElementRepository>();
        services.AddScoped<ILiveElements>(provider => provider.GetRequiredService<EfElementRepository>());
        services.AddSingleton<ICatalogueSnapshot, CatalogueSnapshot>();

        services.AddScoped<SettleHouseTrade>();
        services.AddScoped<TickMarket>();
        services.AddScoped<CopyStockLevels>();
        services.AddScoped<CatalogueQueries>();
        services.AddScoped<MarketQueries>();
        return services;
    }
}
