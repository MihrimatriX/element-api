using Element.Services.Identity.API;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Shared.Extensions;
using Element.Shared.Middleware;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Also refuses to start in Production with development secrets (shared-lib ProductionConfiguration).
builder.AddConsoleLogging("Element.Identity");

builder.Services
    .AddIdentityStorage(builder.Configuration)
    .AddIdentityUseCases(builder.Configuration)
    .AddIdentityIntegrations(builder.Configuration)
    .AddAccessTokens(builder.Configuration);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var healthCheckDatabaseConnectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "";
builder.Services.AddHealthChecks()
    .AddNpgSql(healthCheckDatabaseConnectionString, name: "PostgreSQL");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRequestLogging();
app.UseGlobalExceptionHandling();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapStandardOpsEndpoints("Element.Identity", new Dictionary<string, string>
{
    ["api"] = "/api/v1",
    ["swagger"] = "/swagger",
});

try
{
    // Inside try: a DB that never comes up logs Fatal and exits 1 (restart policy) instead of aborting (exit 134).
    await app.ApplyDatabaseAsync<IdentityAppDbContext>("element_identity_db");
    Log.Information("Starting Identity Service API...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}
