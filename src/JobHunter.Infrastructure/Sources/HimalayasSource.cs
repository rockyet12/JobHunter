using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Himalayas — <c>GET https://himalayas.app/jobs/api?limit=100</c>, paginación por cursor
/// (<c>?cursor=&lt;nextCursor&gt;</c>).
///
/// Esquema (verificado 2026-12-02): <c>{"jobs":[{"title","companyName","excerpt","description",
/// "seniority":["Mid-level"],"employmentType","minSalary","maxSalary","salaryPeriod","currency",
/// "locationRestrictions":[...],"timezoneRestrictions":[...],"categories":[...],"pubDate"(unix),
/// "expiryDate","applicationLink","guid","companySlug"}]}</c>, más <c>nextCursor</c>/<c>totalCount</c> a nivel raíz.
///
/// <c>locationRestrictions</c> es la señal de región más limpia del set. Si viene ausente o vacío el aviso
/// es worldwide; si trae muchísimos países también se trata como worldwide (es un "anywhere" disfrazado).
/// Acepta explícitamente los avisos multi-país.
/// </summary>
public sealed class HimalayasSource : IJobSource
{
    private const string BaseUrl = "https://himalayas.app/jobs/api?limit=100";

    /// <summary>Páginas de cursor a recorrer (100 avisos por página).</summary>
    private const int MaxPages = 3;

    /// <summary>A partir de esta cantidad de países restringidos, la lista equivale a "worldwide".</summary>
    private const int WorldwideCountryThreshold = 40;

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<HimalayasSource> _logger;

    public HimalayasSource(
        JobSourceOptions options,
        ILogger<HimalayasSource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<HimalayasSource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Himalayas";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);
        string? cursor = null;

        for (var page = 0; page < MaxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            if (byId.Count >= _options.MaxPerSource) break;

            var url = string.IsNullOrEmpty(cursor)
                ? BaseUrl
                : $"{BaseUrl}&cursor={Uri.EscapeDataString(cursor)}";

            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) break;

            var before = byId.Count;
            foreach (var job in Parse(doc.RootElement))
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }

            cursor = doc.RootElement.GetString("nextCursor");
            if (string.IsNullOrEmpty(cursor) || byId.Count == before) break;
        }

        _logger.LogInformation("Himalayas: {Count} avisos remotos.", byId.Count);
        return byId.Values.Take(_options.MaxPerSource).ToList();
    }

    /// <summary>Parser puro (sin red): expuesto para los tests con fixtures locales.</summary>
    public IReadOnlyList<JobPosting> Parse(JsonElement root)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var results = new List<JobPosting>();

        foreach (var item in root.GetObjectItems("jobs"))
        {
            var title = item.GetString("title");
            if (string.IsNullOrWhiteSpace(title)) continue;

            // guid es estable; si falta, se cae al link de aplicación.
            var externalId = item.GetString("guid")
                             ?? item.GetString("applicationLink")
                             ?? item.GetString("companySlug");
            if (string.IsNullOrWhiteSpace(externalId)) continue;
            externalId = externalId.Trim();

            var description = RemoteClassifier.ToPlainText(item.GetString("description"));
            var restrictions = item.GetStrings("locationRestrictions");

            var verdict = ClassifyFromRestrictions(
                title,
                restrictions,
                item.GetStrings("seniority"),
                description,
                item.GetStrings("timezoneRestrictions"));

            var seniorityLabel = item.GetStrings("seniority").FirstOrDefault();

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = item.GetString("companyName")?.Trim() ?? "—",
                Url = item.GetString("applicationLink")?.Trim() is { Length: > 0 } link
                    ? link
                    : externalId.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? externalId
                        : $"https://himalayas.app/jobs/{externalId}",
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = restrictions.Count == 0 ? "Worldwide" : string.Join(", ", restrictions),
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = MergeTags(item.GetStrings("categories"), item.GetStrings("parentCategories")),
                SalaryMin = ZeroToNull(item.GetDecimal("minSalary")),
                SalaryMax = ZeroToNull(item.GetDecimal("maxSalary")),
                SalaryCurrency = item.GetString("currency"),
                SalaryPeriod = item.GetString("salaryPeriod"),
                EmploymentType = item.GetString("employmentType"),
                // pubDate es unix. Sin fecha ⇒ FetchedAt: la fuente no expone fecha publicada.
                PublishedAt = item.GetDate("pubDate") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // applicationLink ya apunta a la oferta (a veces en el ATS del empleador).
                HasDirectEmployerLink = true
            });
        }

        return results;
    }

    /// <summary>
    /// Himalayas publica sólo remotos, así que el eje del clasificador es la restricción geográfica:
    /// lista vacía/ausente o con muchísimos países ⇒ worldwide; si no, se clasifica la lista de países.
    /// </summary>
    internal static RemoteVerdict ClassifyFromRestrictions(
        string title,
        IReadOnlyList<string> locationRestrictions,
        IReadOnlyList<string> seniorityLabels,
        string? description,
        IReadOnlyList<string> timezoneRestrictions)
    {
        var seniority = RemoteClassifier.DetectSeniority(title, seniorityLabels.FirstOrDefault());

        // El texto sigue mandando para el eje remoto (descarta híbridos mal etiquetados).
        var isRemote = RemoteClassifier.DetectIsRemote(title, null, description, sourceSaysRemote: true);
        if (!isRemote) return new RemoteVerdict(false, RemoteScope.Unknown, [], seniority);

        var countries = locationRestrictions
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .ToArray();

        var worldwide = countries.Length == 0
                        || countries.Length >= WorldwideCountryThreshold
                        || countries.Any(c => c.Equals("Worldwide", StringComparison.OrdinalIgnoreCase)
                                              || c.Equals("Anywhere", StringComparison.OrdinalIgnoreCase));

        if (worldwide)
            return new RemoteVerdict(true, RemoteScope.Worldwide,
                ["Worldwide", "LATAM", "Americas", "Europe", "APAC"], seniority);

        // Multi-país: se clasifica la lista completa (los países canónicos quedan en Regions).
        var regions = RemoteClassifier.DetectRegions(
            title,
            string.Join(", ", countries),
            description: null,
            extraRegions: countries);

        // Sin zonas horarias declaradas no hay señal de huso; con muchas, el aviso es "any timezone".
        var scope = regions.Count > 0
            ? RemoteClassifier.DetectScope(title, string.Join(", ", countries), null, countries)
            : RemoteScope.CountrySpecific;

        if (timezoneRestrictions.Count >= 8 && scope == RemoteScope.CountrySpecific && regions.Count == 0)
            scope = RemoteScope.GlobalTimezones;

        return new RemoteVerdict(true, scope, regions, seniority);
    }

    private static IReadOnlyList<string> MergeTags(params IReadOnlyList<string>[] groups) =>
        groups.SelectMany(g => g)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static decimal? ZeroToNull(decimal? value) => value is > 0 ? value : null;
}
