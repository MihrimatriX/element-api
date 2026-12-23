using Microsoft.AspNetCore.Mvc.Filters;

namespace Element.Science.Http;

/// <summary>Marks an endpoint that has a table to give for format=csv.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AnswersCsvAttribute : Attribute;

/// <summary>Refuses format=csv everywhere else, and says where it works: JSON for a caller that asked for a table fails later and further away.</summary>
public sealed class JsonOnlyFilter(EndpointDataSource endpoints) : IActionFilter
{
    /// <inheritdoc />
    public void OnActionExecuting(ActionExecutingContext context)
    {
        var request = context.HttpContext.Request;
        var format = request.Query["format"].ToString();
        if (format == "" || format.Equals("json", StringComparison.OrdinalIgnoreCase)
            || context.ActionDescriptor.EndpointMetadata.OfType<AnswersCsvAttribute>().Any())
            return;

        var tables = endpoints.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<AnswersCsvAttribute>() != null)
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText)
            .Distinct() // GET and HEAD of one address can be two endpoints
            .Order();
        context.Result = ApiResult.BadQuery(request, $"This address answers JSON only. format=csv works on {string.Join(", ", tables)}.");
    }

    /// <inheritdoc />
    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
