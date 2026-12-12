using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using VeritasAtlas.Api.Infrastructure;
using VeritasAtlas.Api.Infrastructure.Health;
using Microsoft.AspNetCore.RateLimiting;
using VeritasAtlas.Api.Infrastructure.Auth;
using VeritasAtlas.Infrastructure.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddHttpContextAccessor();
// Keep liveness independent of downstreams; /health/ready tests the actual
// externally configured PostgreSQL connection without exposing credentials.
var readinessConnectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found.");
builder.Services.AddHealthChecks()
    .AddNpgSql(readinessConnectionString, name: "postgresql",
        tags: new[] { "ready" }, timeout: TimeSpan.FromSeconds(8));

builder.Services.AddSingleton<DevUserStore>();
builder.Services.AddSingleton<ProductionBootstrapAuthenticator>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LoginAttemptGuard>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Per-client window: one client cannot lock every user out of login.
    options.AddPolicy(LoginRateLimiting.PolicyName, LoginRateLimiting.Partition);
});
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddScoped<AuthRequestContext>();

var corsOrigins = RuntimeSecurity.ResolveCorsOrigins(
    builder.Configuration,
    builder.Environment.EnvironmentName);

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (corsOrigins.Length > 0)
        {
            policy
                .WithOrigins(corsOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

builder.Services.AddVeritasAtlasInfrastructure(builder.Configuration);
builder.Services.AddScheduledRefresh(builder.Configuration);

ProductionBootstrapAuthenticator.ValidateConfiguration(
    builder.Configuration, builder.Environment.EnvironmentName);

// Resolve (and fail closed on) JWT secret, lifetime and validation settings
// at startup rather than at the first login.
var tokenValidationParameters = RuntimeSecurity.CreateTokenValidationParameters(
    builder.Configuration,
    builder.Environment.EnvironmentName);
_ = RuntimeSecurity.ResolveJwtLifetime(builder.Configuration);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.SaveToken = true;
        options.MapInboundClaims = true;

        options.TokenValidationParameters = tokenValidationParameters;
        // VER-P0-02 (#79): server-revocable sessions on every endpoint.
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = AccessTokenRevocation.ValidateAsync
        };
    });

// VER-P0-02: deny by default. Every endpoint requires an authenticated
// principal unless it opts out explicitly with [AllowAnonymous] /
// AllowAnonymous() (login, public auth diagnostics, health probes).
builder.Services.AddAuthorization(options =>
{
    // VER-P0-01 (#264): an authenticated principal must also carry only known roles. The default policy covers
    // bare [Authorize]; the fallback covers everything else.
    options.DefaultPolicy = KnownRoles.BuildPolicy();
    options.FallbackPolicy = KnownRoles.BuildPolicy();
});

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseRouting();
app.UseRateLimiter();
app.UseCors("Frontend");

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = HealthEndpointPredicates.IsLiveness
}).AllowAnonymous();
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = HealthEndpointPredicates.IsLiveness
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = HealthEndpointPredicates.IsReadiness
}).AllowAnonymous();
app.MapControllers();

app.Run();
