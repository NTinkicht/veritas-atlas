using VeritasAtlas.Application.Interfaces;

namespace VeritasAtlas.Api.Infrastructure;

/// <summary>
/// VER-P1-03 slice 1 (#477): optional in-process scheduled source refresh. It is registered only when
/// <c>ScheduledRefresh:Enabled</c> is true (default false); it never touches the pre-serve freshness gate.
/// </summary>
public static class ScheduledRefresh
{
    public const string Section = "ScheduledRefresh";

    public static ScheduledRefreshOptions ReadOptions(IConfiguration configuration)
    {
        var s = configuration.GetSection(Section);
        var d = new ScheduledRefreshOptions();
        return new ScheduledRefreshOptions(
            bool.TryParse(s["Enabled"], out var enabled) && enabled,
            int.TryParse(s["IntervalSeconds"], out var i) ? i : d.IntervalSeconds,
            int.TryParse(s["BatchSize"], out var b) ? b : d.BatchSize,
            long.TryParse(s["DefaultMaxAgeSeconds"], out var m) ? m : d.DefaultMaxAgeSeconds).Normalize();
    }

    public static IServiceCollection AddScheduledRefresh(this IServiceCollection services, IConfiguration configuration)
    {
        var options = ReadOptions(configuration);
        services.AddSingleton(options);
        services.AddSingleton<RefreshRetryDeadlines>();
        services.AddScoped<SourceRefreshRunner>();
        if (options.Enabled) services.AddHostedService<ScheduledRefreshHostedService>();
        return services;
    }
}

public sealed class ScheduledRefreshHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ScheduledRefreshOptions _options;
    private readonly ILogger<ScheduledRefreshHostedService> _log;

    public ScheduledRefreshHostedService(
        IServiceScopeFactory scopes, ScheduledRefreshOptions options, ILogger<ScheduledRefreshHostedService> log)
    {
        _scopes = scopes;
        _options = options;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.IntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var summary = await scope.ServiceProvider.GetRequiredService<SourceRefreshRunner>()
                    .RunOnceAsync(_options, stoppingToken);
                _log.LogInformation("Scheduled refresh: scanned {Scanned}, due {Due}, attempted {Attempted}, failed {Failed}.",
                    summary.Scanned, summary.Due, summary.Attempted, summary.Failed);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _log.LogError(ex, "Scheduled refresh tick failed.");
            }
        }
    }
}
