using System.Security.Claims;
using System.Text;
using Element.Services.Identity.API;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Services.Identity.Infrastructure.Services;
using Element.Shared.Extensions;
using Element.Shared.Middleware;
using Element.Shared.Sessions;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Serilog;

// How often the outbox delivery service looks for an event to send when it has nothing to do.
var outboxQueryDelay = TimeSpan.FromSeconds(5);

var builder = WebApplication.CreateBuilder(args);

// Also refuses to start in Production with development secrets (shared-lib ProductionConfiguration).
builder.AddConsoleLogging("Element.Identity");

builder.Services.AddDbContext<IdentityAppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Persisted Data Protection keys keep reset and verification links valid across container restarts.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Element.Identity");
var dataProtectionKeyPath = builder.Configuration["DataProtection:KeyPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeyPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath));
}

// Password-reset and e-mail verification links expire after one hour.
builder.Services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));

builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
    {
        // Length over complexity: at least 10 characters, no forced character classes.
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredLength = 10;
        options.User.RequireUniqueEmail = true;

        // Five wrong passwords lock the account for 15 minutes.
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddEntityFrameworkStores<IdentityAppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<ApiKeyService>();
// The web session: a short-lived access token and a refresh token in two httpOnly cookies (ADR 0009).
builder.Services.AddScoped<SessionService>();
builder.Services.AddSingleton<SessionCookies>();
builder.Services.Configure<WebSessionOptions>(builder.Configuration.GetSection("Session"));
// The gateway remembers a validated API key in Redis and trusts an access token until it runs out;
// a revoked key and an ended session are marked there at once (ADR 0007, ADR 0009).
builder.Services.AddSingleton<IGatewayKeyCache, RedisGatewayKeyCache>();

// Account deletion is announced to the other services (UserDeletedEvent), now and once more later.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<AccountErasureService>();
builder.Services.Configure<AccountErasureOptions>(builder.Configuration.GetSection("AccountErasure"));
builder.Services.AddHostedService<AccountErasureFollowUp>();

// The only thing this service says on the bus is UserDeletedEvent, and it listens to nothing.
builder.Services.AddMassTransit(bus =>
{
    // Transactional outbox (ADR 0003): the event is a row committed with the deletion; a delivery service
    // sends it afterwards. A deletion made while the broker is down is announced when it is back.
    bus.AddEntityFrameworkOutbox<IdentityAppDbContext>(outbox =>
    {
        outbox.UsePostgres();
        outbox.UseBusOutbox();
        outbox.QueryDelay = outboxQueryDelay;
    });

    // Sign-in must not depend on the broker: without it /health reports Degraded (HTTP 200), not Unhealthy.
    bus.ConfigureHealthCheckOptions(health => health.MinimalFailureStatus = HealthStatus.Degraded);

    bus.UsingRabbitMq((_, rabbit) => rabbit.ConfigureRabbitMqHost(builder.Configuration));
});
builder.Services.AddSingleton<IAccountMailer, AccountMailer>();

// An empty CAPTCHA_SECRET_KEY turns the Turnstile check off (local/dev).
builder.Services.AddHttpClient<ICaptchaVerifier, TurnstileCaptchaVerifier>(client => client.Timeout = TimeSpan.FromSeconds(10));

var jwtSecret = builder.Configuration["JwtSettings:Secret"]
    ?? throw new InvalidOperationException("JWT Secret not configured.");
builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = RejectTokenOfStaleOrEndedSessionAsync,
        };
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["JwtSettings:Issuer"] ?? TokenService.DefaultIssuer,
            ValidAudience = builder.Configuration["JwtSettings:Audience"] ?? TokenService.DefaultAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = WebSession.ClockSkew,
        };
    });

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

// Changing or resetting the password rotates the security stamp, so every JWT issued before
// that moment is rejected here. A deleted account is rejected the same way, and so is a token
// whose session was signed out, ran out or was ended for a reused refresh token.
static async Task RejectTokenOfStaleOrEndedSessionAsync(TokenValidatedContext context)
{
    var services = context.HttpContext.RequestServices;
    var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
    var userId = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    var user = userId is null ? null : await userManager.FindByIdAsync(userId);
    var tokenSecurityStamp = context.Principal?.FindFirst(TokenService.SecurityStampClaimType)?.Value;

    if (user is null
        || tokenSecurityStamp != user.SecurityStamp
        || !Guid.TryParse(context.Principal?.FindFirst(WebSession.SessionIdClaim)?.Value, out var sessionId)
        || !await services.GetRequiredService<SessionService>().IsOpenAsync(sessionId, user.Id))
    {
        context.Fail("Session expired. Sign in again.");
    }
}
