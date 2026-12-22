
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Scalar.AspNetCore;
using SVS.Api.Auth;
using SVS.Api.BackgroundServices;
using SVS.Api.Endpoints;
using SVS.Application;
using SVS.Application.Auth;
using SVS.Application.Common.Interfaces;
using SVS.Infrastructure;

var builder = WebApplication.CreateBuilder(args);


var connectionString = builder.Configuration
    .GetConnectionString("Default");

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:Default is required.");
}

try
{
    _ = new NpgsqlConnectionStringBuilder(connectionString);
}
catch (ArgumentException)
{
    throw new InvalidOperationException(
        "ConnectionStrings:Default has an invalid format.");
}
catch (FormatException)
{
    throw new InvalidOperationException(
        "ConnectionStrings:Default has an invalid format.");
}


var authOptions = builder.Configuration
    .GetSection("Auth")
    .Get<AuthOptions>() ?? new AuthOptions();

if (string.IsNullOrWhiteSpace(authOptions.Jwt?.Key) ||
    Encoding.UTF8.GetByteCount(authOptions.Jwt.Key) < 32)
{
    throw new InvalidOperationException(
        "Auth:Jwt:Key must contain at least 32 bytes. " +
        "Configure it using user-secrets or the " +
        "Auth__Jwt__Key environment variable.");
}


builder.Services.AddSvsApplication();

builder.Services.AddSvsInfrastructure(
    connectionString,
    builder.Configuration);

builder.Services.AddHostedService<AiJobPollingService>();
builder.Services.AddHostedService<LiveSessionPollingService>();

builder.Services.AddOpenApi();

builder.Services.AddHttpContextAccessor();

builder.Services.AddScoped<ICurrentUser, CurrentUser>();

builder.Services.AddSingleton<
    IPasswordService,
    AspNetPasswordService>();

builder.Services.AddSingleton<
    IAccessTokenFactory,
    JwtAccessTokenFactory>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;

        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = authOptions.Jwt.Issuer,

            ValidateAudience = true,
            ValidAudience = authOptions.Jwt.Audience,

            ValidateIssuerSigningKey = true,

            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(authOptions.Jwt.Key)),

            ValidAlgorithms = new[]
            {
                SecurityAlgorithms.HmacSha256
            },

            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),

            NameClaimType = "name"
        };
    });


builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .Build());

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode =
        StatusCodes.Status429TooManyRequests;

    o.AddPolicy("auth", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddProblemDetails();

var corsOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

foreach (var origin in corsOrigins)
{
    if (!Uri.TryCreate(
            origin,
            UriKind.Absolute,
            out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttp &&
         uri.Scheme != Uri.UriSchemeHttps) ||
        string.IsNullOrWhiteSpace(uri.Host) ||
        !string.IsNullOrEmpty(uri.UserInfo) ||
        !string.Equals(
            origin,
            uri.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Cors:AllowedOrigins contains an invalid origin. " +
            "Use scheme://host[:port] without a trailing slash.");
    }
}

if (corsOrigins.Length > 0)
{
    builder.Services.AddCors(o =>
        o.AddDefaultPolicy(p =>
            p.WithOrigins(corsOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()));
}

var app = builder.Build();

app.UseExceptionHandler();

if (corsOrigins.Length > 0)
{
    app.UseCors();
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

app.MapHealthChecks("/health").AllowAnonymous();

app.MapAuthEndpoints();
app.MapRecordingEndpoints();
app.MapLiveEndpoints();
app.MapSpaceEndpoints();

app.Run();
