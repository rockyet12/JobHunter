using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Arbeitnow — <c>GET https://www.arbeitnow.com/api/job-board-api</c> (paginado con <c>?page=N</c>).
///
/// Esquema (verificado 2026-12-02): <c>{"data":[{"slug","company_name","title","description",
/// "remote":true/false,"location","tags":[],"job_types":[],"created_at":unix}],"links":{...},"meta":{...}}</c>.
///
/// Es un board alemán con mayoría de puestos <b>presenciales</b> en Berlín: se descarta todo lo que no
/// tenga <c>remote == true</c>. El flag estructurado manda; el clasificador igual se ejecuta para
/// descartar los "remote" que en el texto se declaran híbridos.
/// </summary>
public sealed class ArbeitnowSource : IJobSource
{
    private const string BaseUrl = "https://www.arbeitnow.com/api/job-board-api";

    /// <summary>Páginas a recorrer: cada una trae hasta 300 avisos y sólo ~7% son remotos.</summary>
    private const int MaxPages = 3;

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<ArbeitnowSource> _logger;

    public ArbeitnowSource(
        JobSourceOptions options,
        ILogger<ArbeitnowSource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<ArbeitnowSource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Arbeitnow";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);
        var discardedOnSite = 0;

        for (var page = 1; page <= MaxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            if (byId.Count >= _options.MaxPerSource) break;

            var url = page == 1 ? BaseUrl : $"{BaseUrl}?page={page}";
            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) break; // error de red: se corta la paginación y se devuelve lo obtenido

            var (jobs, onSite) = ParseWithStats(doc.RootElement);
            discardedOnSite += onSite;

            var before = byId.Count;
            foreach (var job in jobs)
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }

            // Página sin avisos nuevos (o última página): no tiene sentido seguir pagando requests.
            if (byId.Count == before) break;
        }

        _logger.LogInformation(
            "Arbeitnow: {Count} avisos remotos ({Discarded} on-site/híbridos descartados).",
            byId.Count, discardedOnSite);

        return byId.Values.Take(_options.MaxPerSource).ToList();
    }

    /// <summary>Parser puro (sin red): expuesto para los tests con fixtures locales.</summary>
    public IReadOnlyList<JobPosting> Parse(JsonElement root) => ParseWithStats(root).Jobs;

    internal (IReadOnlyList<JobPosting> Jobs, int DiscardedOnSite) ParseWithStats(JsonElement root)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var results = new List<JobPosting>();
        var discarded = 0;

        foreach (var item in root.GetObjectItems("data"))
        {
            // Filtro obligatorio: Arbeitnow mezcla on-site con remoto.
            if (item.GetBool("remote") is not true)
            {
                discarded++;
                continue;
            }

            var externalId = item.GetString("slug") ?? item.GetString("url");
            if (string.IsNullOrWhiteSpace(externalId)) continue;

            var title = item.GetString("title");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var description = RemoteClassifier.ToPlainText(item.GetString("description"));
            var location = item.GetString("location");

            var verdict = RemoteClassifier.Classify(
                title,
                location,
                description,
                jobLevel: null,
                // El board ya marcó la vacante como remota; el texto confirmaría la modalidad.
                sourceSaysRemote: true);

            // Si el aviso se declara híbrido/presencial en el texto, no es elegible.
            if (!verdict.IsRemote)
            {
                discarded++;
                continue;
            }

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = item.GetString("company_name")?.Trim() ?? "—",
                Url = item.GetString("url")?.Trim() is { Length: > 0 } url
                    ? url
                    : $"https://www.arbeitnow.com/jobs/{externalId}",
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = location,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = item.GetStrings("tags").Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                // Arbeitnow no expone salario en la API.
                SalaryMin = null,
                SalaryMax = null,
                SalaryCurrency = null,
                SalaryPeriod = null,
                EmploymentType = item.GetStrings("job_types").FirstOrDefault(),
                // created_at es unix (segundos). Sin fecha ⇒ FetchedAt: la fuente no la expone.
                PublishedAt = item.GetDate("created_at") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // `url` apunta a arbeitnow.com; no expone el link del empleador.
                HasDirectEmployerLink = false
            });
        }

        return (results, discarded);
    }
}
