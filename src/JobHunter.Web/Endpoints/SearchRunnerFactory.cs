using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Web.Endpoints;

/// <summary>
/// Construye un <see cref="SearchRunner"/> con las opciones de cada request (minScore/maxResults
/// vienen por query o body) y guarda el último reporte para que <c>/api/report</c> pueda reutilizarlo
/// cuando los parámetros coinciden.
/// </summary>
public sealed class SearchRunnerFactory(
    IServiceProvider services,
    SearchOptions defaults)
{
    private readonly Lock _gate = new();
    private CachedReport? _last;

    /// <summary>Opciones por defecto tomadas de configuración.</summary>
    public SearchOptions Defaults { get; } = defaults;

    /// <summary>Crea un runner con las opciones pedidas por el cliente.</summary>
    public SearchRunner Create(int minScore, int maxResults)
    {
        var options = new SearchOptions
        {
            MinScore = Math.Clamp(minScore, 0, 100),
            MaxResults = Math.Clamp(maxResults, 1, 500),
            RemoteOnly = Defaults.RemoteOnly,
            RequiredRegions = Defaults.RequiredRegions
        };

        return new SearchRunner(
            services.GetServices<IJobSource>(),
            services.GetRequiredService<IProfileProvider>(),
            services.GetRequiredService<IMatchScorer>(),
            options);
    }

    /// <summary>Guarda el último reporte ejecutado (se usa como caché corta para los reportes).</summary>
    public void Cache(SearchReport report, int minScore, int maxResults)
    {
        lock (_gate)
            _last = new CachedReport(report, minScore, maxResults);
    }

    /// <summary>
    /// Reporte vigente si coincide con los parámetros y no está viejo (5 min); si no, ejecuta uno nuevo.
    /// </summary>
    public async Task<SearchReport> GetOrRunAsync(int minScore, int maxResults, CancellationToken ct)
    {
        CachedReport? cached;
        lock (_gate)
            cached = _last;

        if (cached is not null
            && cached.MinScore == Math.Clamp(minScore, 0, 100)
            && cached.MaxResults == Math.Clamp(maxResults, 1, 500)
            && cached.Report.GeneratedAt > DateTimeOffset.UtcNow.AddMinutes(-5))
        {
            return cached.Report;
        }

        var report = await Create(minScore, maxResults).RunAsync(ct);
        Cache(report, minScore, maxResults);
        return report;
    }

    private sealed record CachedReport(SearchReport Report, int MinScore, int MaxResults);
}
