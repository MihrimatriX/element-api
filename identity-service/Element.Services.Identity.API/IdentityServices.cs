using System.Text;
using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Services.Identity.Infrastructure.Services;
using Element.Shared.Extensions;
using Element.Shared.Sessions;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Element.Services.Identity.API;

/// <summary>Puts the service together: the use cases, and behind each of their ports the adapter that serves it.</summary>
internal static class IdentityServices
{
    private const string DefaultPublicWebOrigin = "http://localhost:5173";

    // How often the outbox delivery service looks for an event to send when it has nothing to do.
    private static readonly TimeSpan OutboxQueryDelay = TimeSpan.FromSeconds(5);

    /// <summary>The use cases and what they need that is neither stored nor sent: clock, lifetimes, catalogue, mail texts.</summary>
    public static IServiceCollection AddIdentityUseCases(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SignInService>();
        services.AddScoped<SessionService>();
        services.AddScoped<PasswordService>();
        services.AddScoped<EmailVerificationService>();
        services.AddScoped<AccountService>();
        services.AddScoped<AccountExportService>();
        services.AddScoped<AccountErasureService>();
        services.AddScoped<AccountAccess>();
        services.AddScoped<ApiKeyService>();
        services.AddScoped<WebhookService>();
        services.AddScoped<LearningService>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<WebSessionOptions>().Bind(configuration.GetSection("Session"))
            .Validate(
                session => session is { IdleDays: > 0, LongestDays: > 0 } && session.EndedMarkRetryEvery > TimeSpan.Zero,
                "Session:IdleDays, Session:LongestDays and Session:EndedMarkRetryEvery must be positive.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<WebSessionOptions>>().Value.ToLifetimes());
        services.AddSingleton(_ => LearningCatalogueFile.Load());
        services.AddSingleton(provider => new AccountMails(
            provider.GetRequiredService<IConfiguration>()["PUBLIC_WEB_ORIGIN"] ?? DefaultPublicWebOrigin));
        return services;
    }

    /// <summary>PostgreSQL behind the repositories, and ASP.NET Identity behind the account ports.</summary>
    public static IServiceCollection AddIdentityStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<IdentityAppDbContext>(options => options.UseNpgsql(configuration.GetConnectionString("DefaultConnection")));

        // Persisted Data Protection keys keep reset and verification links valid across container restarts.
        var dataProtection = services.AddDataProtection().SetApplicationName("Element.Identity");
        var dataProtectionKeyPath = configuration["DataProtection:KeyPath"];
        if (!string.IsNullOrWhiteSpace(dataProtectionKeyPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath));
        }

        // Password-reset and e-mail verification links expire after one hour.
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));

        services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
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

        services.AddScoped<IdentityAccounts>();
        services.AddScoped<IAccounts>(provider => provider.GetRequiredService<IdentityAccounts>());
        services.AddScoped<IAccountPasswords>(provider => provider.GetRequiredService<IdentityAccounts>());
        services.AddScoped<IEmailConfirmation>(provider => provider.GetRequiredService<IdentityAccounts>());
        services.AddScoped<ITransactions, EfTransactions>();
        services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
        services.AddScoped<ISessionRepository, SessionRepository>();
        services.AddScoped<IWebhookRepository, WebhookRepository>();
        services.AddScoped<ILearningRepository, LearningRepository>();
        services.AddScoped<IErasureRepository, ErasureRepository>();
        services.AddScoped<IMailSlots, MailSlots>();
        return services;
    }

    /// <summary>What the service talks to besides its database: the gateway's Redis, SMTP, the captcha check and RabbitMQ.</summary>
    public static IServiceCollection AddIdentityIntegrations(this IServiceCollection services, IConfiguration configuration)
    {
        // The gateway remembers a validated API key in Redis and trusts an access token until it runs out;
        // a revoked key and an ended session are marked there at once (ADR 0007, ADR 0009).
        services.AddSingleton<IGatewayKeyCache, RedisGatewayKeyCache>();
        services.AddHostedService<EndedSessionMarkJob>();

        services.AddSingleton<IAccountMailer, AccountMailer>();

        // An empty CAPTCHA_SECRET_KEY turns the Turnstile check off (local/dev).
        services.AddHttpClient<ICaptchaVerifier, TurnstileCaptchaVerifier>(client => client.Timeout = TimeSpan.FromSeconds(10));

        // Account deletion is announced to the other services (UserDeletedEvent), now and once more later.
        services.AddScoped<IDeletionAnnouncer, OutboxDeletionAnnouncer>();
        services.Configure<AccountErasureOptions>(configuration.GetSection("AccountErasure"));
        services.AddHostedService<AccountErasureFollowUp>();

        // The only thing this service says on the bus is UserDeletedEvent, and it listens to nothing.
        services.AddMassTransit(bus =>
        {
            // Transactional outbox (ADR 0003): the event is a row committed with the deletion; a delivery service
            // sends it afterwards. A deletion made while the broker is down is announced when it is back.
            bus.AddEntityFrameworkOutbox<IdentityAppDbContext>(outbox =>
            {
                outbox.UsePostgres();
                outbox.UseBusOutbox();
                outbox.QueryDelay = OutboxQueryDelay;
            });

            // Sign-in must not depend on the broker: without it /health reports Degraded (HTTP 200), not Unhealthy.
            bus.ConfigureHealthCheckOptions(health => health.MinimalFailureStatus = HealthStatus.Degraded);

            bus.UsingRabbitMq((_, rabbit) => rabbit.ConfigureRabbitMqHost(configuration));
        });
        return services;
    }

    /// <summary>
    /// The access token: issued by <see cref="TokenService"/>, validated here with the same settings, and
    /// checked against the account and the session by <see cref="AccessTokenGuard"/>. The key that refresh tokens
    /// are derived with comes from the same secret.
    /// </summary>
    public static IServiceCollection AddAccessTokens(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAccessTokens, TokenService>();
        services.AddSingleton<SessionCookies>();

        var jwtSecret = configuration["JwtSettings:Secret"] ?? throw new InvalidOperationException("JWT Secret not configured.");
        services.AddSingleton(RenewalKey.DerivedFrom(jwtSecret));
        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.Events = new JwtBearerEvents { OnTokenValidated = AccessTokenGuard.RejectTokenOfStaleOrEndedSessionAsync };
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = configuration["JwtSettings:Issuer"] ?? TokenService.DefaultIssuer,
                    ValidAudience = configuration["JwtSettings:Audience"] ?? TokenService.DefaultAudience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ClockSkew = WebSession.ClockSkew,
                };
            });
        return services;
    }
}
