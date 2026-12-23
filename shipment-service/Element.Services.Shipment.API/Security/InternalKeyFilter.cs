using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Element.Services.Shipment.API.Security;

/// <summary>
/// Lets a request in only with the INTERNAL_API_KEY header the gateway and the other services send. Registered for
/// every controller of the service (see <see cref="ShipmentHttpApi"/>), so a new action is closed until somebody
/// opens it. Compares in constant time, and lets nobody in while no key is configured.
/// </summary>
public sealed class InternalKeyFilter(IConfiguration configuration) : IAuthorizationFilter
{
    /// <summary>Name of both the request header and the configuration key.</summary>
    public const string HeaderName = "INTERNAL_API_KEY";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!IsInternalKey(context.HttpContext.Request.Headers[HeaderName].ToString()))
        {
            context.Result = new UnauthorizedResult();
        }
    }

    private bool IsInternalKey(string presented)
    {
        var expected = configuration[HeaderName];
        return !string.IsNullOrEmpty(expected)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));
    }
}
