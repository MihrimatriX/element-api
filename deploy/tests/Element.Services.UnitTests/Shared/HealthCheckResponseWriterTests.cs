using System.Text;
using System.Text.Json;
using Element.Shared.Health;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Element.Services.UnitTests.Shared;

/// <summary>Scripts and dashboards parse the health body of every service the same way.</summary>
public class HealthCheckResponseWriterTests
{
    [Fact]
    public async Task Body_NamesTheStateAndEachCheck_WithoutTheReasonOfAFailure()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var report = new HealthReport(
            new Dictionary<string, HealthReportEntry>
            {
                ["Redis"] = new(HealthStatus.Degraded, "Host=redis;Password=secret", TimeSpan.FromMilliseconds(12.3456),
                    new InvalidOperationException("Password=secret"), data: null),
                ["PostgreSQL"] = new(HealthStatus.Healthy, null, TimeSpan.FromMilliseconds(3), null, null),
            },
            TimeSpan.FromMilliseconds(15));

        await HealthCheckResponseWriter.WriteJsonResponse(context, report);

        var body = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        using var health = JsonDocument.Parse(body);
        health.RootElement.GetProperty("status").GetString().Should().Be("Degraded");
        health.RootElement.GetProperty("checks").EnumerateArray()
            .Select(check => (check.GetProperty("name").GetString(), check.GetProperty("ok").GetBoolean(), check.GetProperty("ms").GetDouble()))
            .Should().Equal(("Redis", false, 12.35), ("PostgreSQL", true, 3));
        // /health is public: the reason of a failure belongs in the log.
        body.Should().NotContain("secret");
    }
}
