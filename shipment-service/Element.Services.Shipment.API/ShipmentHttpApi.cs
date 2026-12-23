using Element.Services.Shipment.API.Controllers;
using Element.Services.Shipment.API.Security;

namespace Element.Services.Shipment.API;

/// <summary>Registers the read API together with its key check, so no host can have the one without the other.</summary>
public static class ShipmentHttpApi
{
    public static IServiceCollection AddShipmentHttpApi(this IServiceCollection services)
    {
        services.AddControllers(options => options.Filters.Add<InternalKeyFilter>())
            .AddApplicationPart(typeof(ShipmentsController).Assembly);
        return services;
    }
}
