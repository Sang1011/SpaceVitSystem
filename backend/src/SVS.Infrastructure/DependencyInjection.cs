using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SVS.Application.Auth;
using SVS.Application.Common.Interfaces;
using SVS.Application.Transcription;
using SVS.Infrastructure.AiService;
using SVS.Infrastructure.Media;
using SVS.Infrastructure.Notifications;
using System.Text;

namespace SVS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSvsInfrastructure(
        this IServiceCollection services, string connectionString, IConfiguration configuration)
    {
        services.AddDbContext<SvsDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<SvsDbContext>());

        services.AddHealthChecks().AddDbContextCheck<SvsDbContext>("database");

        RegisterValidatedOptions(services, configuration);

        services.AddHttpClient<IAiJobClient, HttpAiJobClient>(ConfigureAiClient);
        services.AddHttpClient<ILiveAiClient, HttpLiveAiClient>(ConfigureAiClient);

        services.AddSingleton<IMediaStorage, LocalMediaStorage>();
        services.AddSingleton<IJobProgressNotifier, NullJobProgressNotifier>();

        return services;
    }

    private static void ConfigureAiClient(IServiceProvider sp, HttpClient client)
    {
        var o = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
        if (string.IsNullOrWhiteSpace(o.ApiKey))
            throw new InvalidOperationException("Thiếu cấu hình AiService:ApiKey (đặt bằng user-secrets hoặc biến môi trường AiService__ApiKey)");
        client.BaseAddress = new Uri(o.BaseUrl);
        client.Timeout = TimeSpan.FromSeconds(o.RequestTimeoutSeconds);
        client.DefaultRequestHeaders.Add("X-Api-Key", o.ApiKey);
    }


    private static void RegisterValidatedOptions(
        IServiceCollection services,
        IConfiguration configuration)
    {
        // Authentication
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection("Auth"))
            .Validate(
                o => o.Jwt is not null &&
                     !string.IsNullOrWhiteSpace(o.Jwt.Key) &&
                     Encoding.UTF8.GetByteCount(o.Jwt.Key) >= 32,
                "Auth:Jwt:Key must contain at least 32 bytes.")
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.Jwt?.Issuer),
                "Auth:Jwt:Issuer is required.")
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.Jwt?.Audience),
                "Auth:Jwt:Audience is required.")
            .Validate(
                o => o.Jwt is not null &&
                     o.Jwt.AccessTokenMinutes > 0,
                "Auth:Jwt:AccessTokenMinutes must be greater than 0.")
            .Validate(
                o => o.RefreshTokenDays > 0,
                "Auth:RefreshTokenDays must be greater than 0.")
            .Validate(
                o => o.InvitationDays > 0,
                "Auth:InvitationDays must be greater than 0.")
            .Validate(
                o => o.RefreshGraceSeconds >= 0,
                "Auth:RefreshGraceSeconds must not be negative.")
            .Validate(
                o => o.MinPasswordLength >= 8,
                "Auth:MinPasswordLength must be at least 8.")
            .ValidateOnStart();

        // AI Service
        services.AddOptions<AiServiceOptions>()
            .Bind(configuration.GetSection("AiService"))
            .Validate(
                o => Uri.TryCreate(
                         o.BaseUrl,
                         UriKind.Absolute,
                         out var uri) &&
                     (uri.Scheme == Uri.UriSchemeHttp ||
                      uri.Scheme == Uri.UriSchemeHttps) &&
                     !string.IsNullOrWhiteSpace(uri.Host),
                "AiService:BaseUrl must be a valid HTTP or HTTPS URL.")
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.ApiKey) &&
                     !o.ApiKey.Contains('\r') &&
                     !o.ApiKey.Contains('\n'),
                "AiService:ApiKey is required and must be valid.")
            .Validate(
                o => o.PollIntervalSeconds > 0,
                "AiService:PollIntervalSeconds must be greater than 0.")
            .Validate(
                o => o.RequestTimeoutSeconds > 0,
                "AiService:RequestTimeoutSeconds must be greater than 0.")
            .ValidateOnStart();

        // Media storage
        services.AddOptions<MediaOptions>()
            .Bind(configuration.GetSection("Media"))
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.RootPath),
                "Media:RootPath is required.")
            .Validate(
                o => o.MaxUploadBytes > 0,
                "Media:MaxUploadBytes must be greater than 0.")
            .ValidateOnStart();

        // Live recording
        services.AddOptions<LiveOptions>()
            .Bind(configuration.GetSection("Live"))
            .Validate(
                o => double.IsFinite(o.DefaultChunkSec) &&
                     o.DefaultChunkSec > 0,
                "Live:DefaultChunkSec must be finite and greater than 0.")
            .Validate(
                o => o.MaxChunkBytes > 0,
                "Live:MaxChunkBytes must be greater than 0.")
            .Validate(
                o => o.MaxSessionSeconds > 0,
                "Live:MaxSessionSeconds must be greater than 0.")
            .Validate(
                o => o.AbandonAfterSeconds > 0,
                "Live:AbandonAfterSeconds must be greater than 0.")
            .Validate(
                o => double.IsFinite(o.FinalizeWaitMissingSeconds) &&
                     o.FinalizeWaitMissingSeconds >= 0,
                "Live:FinalizeWaitMissingSeconds must be finite and non-negative.")
            .Validate(
                o => o.PollIntervalSeconds > 0,
                "Live:PollIntervalSeconds must be greater than 0.")
            .Validate(
                o => o.MaxSeq > 0,
                "Live:MaxSeq must be greater than 0.")
            .ValidateOnStart();
    }

}
