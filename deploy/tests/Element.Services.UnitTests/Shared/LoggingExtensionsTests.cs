using Element.Shared.Extensions;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Shared;

/// <summary>What the console log of every .NET service contains, and what it leaves out.</summary>
public class LoggingExtensionsTests
{
    [Theory]
    [InlineData("Element.Services.Anything", true)]
    // YARP's information lines carry the full URL, query string included: what a visitor searched for.
    [InlineData("Yarp.ReverseProxy.Forwarder.HttpForwarder", false)]
    // HttpClient's too, and catalog-service calls inventory-service all day.
    [InlineData("System.Net.Http.HttpClient.identity-service.LogicalHandler", false)]
    [InlineData("Microsoft.AspNetCore.Hosting.Diagnostics", false)]
    public async Task OnlyOurOwnCode_LogsAtInformation(string category, bool logged)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.AddConsoleLogging("Element.Test");
        await using var app = builder.Build();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

        logger.IsEnabled(LogLevel.Information).Should().Be(logged);
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue();
    }
}
