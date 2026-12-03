using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Empleadores con Greenhouse — <c>GET https://boards-api.greenhouse.io/v1/boards/{board}/jobs?content=true</c>.
///
/// Es un ATS, no un agregador: <c>absolute_url</c> apunta a la oferta en el sitio del empleador,
/// así que no hay muro de pago ni registro para verla o postularse. Ese es justamente el punto:
/// RemoteOK y Jobicy mandan a su propia página, que en RemoteOK está detrás de una suscripción.
///
/// Esquema (verificado 2026-12-02): <c>{"jobs":[{"id","title","absolute_url","location":{"name"},
/// "content"(HTML escapado),"updated_at","first_published","company_name","departments":[...],
/// "offices":[...],"metadata":[...]}]}</c>.
///
/// <c>location.name</c> trae la restricción ("Remote, Canada; Remote, United States", "Remote - US").
/// Se clasifica con el clasificador normal, así que las ofertas "Remote US only" quedan fuera por
/// región y sólo sobreviven las que cubren LATAM/Worldwide.
/// </summary>
public sealed class GreenhouseSource : IJobSource
{
    private const string BaseUrl = "https://boards-api.greenhouse.io/v1/boards";

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<GreenhouseSource> _logger;

    public GreenhouseSource(
        JobSourceOptions options,
        ILogger<GreenhouseSource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<GreenhouseSource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Greenhouse";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);

        foreach (var board in _options.GreenhouseBoards)
        {
            ct.ThrowIfCancellationRequested();
            if (byId.Count >= _options.MaxPerSource) break;
            if (string.IsNullOrWhiteSpace(board)) continue;

            var url = $"{BaseUrl}/{Uri.EscapeDataString(board.Trim())}/jobs?content=true";
            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) continue; // board inexistente o caído: se sigue con el resto

            foreach (var job in Parse(doc.RootElement, board.Trim()))
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }
        }

        _logger.LogInformation("Greenhouse: {Count} avisos remotos con link directo.", byId.Count);
        return byId.Values.Take(_options.MaxPerSource).ToList();
    }

    /// <summary>Parser puro (sin red): expuesto para los tests con fixtures locales.</summary>
    public IReadOnlyList<JobPosting> Parse(JsonElement root) => Parse(root, "board");

    internal IReadOnlyList<JobPosting> Parse(JsonElement root, string board)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var results = new List<JobPosting>();

        foreach (var item in root.GetObjectItems("jobs"))
        {
            var externalId = item.GetString("id") ?? item.GetString("internal_job_id");
            var title = item.GetString("title");
            if (string.IsNullOrWhiteSpace(externalId) || string.IsNullOrWhiteSpace(title)) continue;

            var location = item.GetPropertyOrNull("location") is { } loc
                ? loc.GetString("name")
                : null;
            var description = RemoteClassifier.ToPlainText(item.GetString("content"));

            // Greenhouse agrega `content` escapado (&lt;p&gt;...). Se decodifica antes de limpiar.
            description = RemoteClassifier.ToPlainText(System.Net.WebUtility.HtmlDecode(description));

            var verdict = RemoteClassifier.Classify(
                title,
                location,
                description,
                // Greenhouse no marca remoto: el clasificador decide con la ubicación y el texto.
                sourceSaysRemote: null);

            // Sólo remotos: el radar es de trabajo 100% remoto.
            if (!verdict.IsRemote) continue;

            var company = item.GetString("company_name")?.Trim();
            if (string.IsNullOrWhiteSpace(company)) company = Prettify(board);

            var url = item.GetString("absolute_url")?.Trim();

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = company,
                Url = string.IsNullOrWhiteSpace(url)
                    ? $"https://boards.greenhouse.io/{board}"
                    : url,
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = location,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = MergeTags(item.GetStrings("departments"), item.GetStrings("offices")),
                // Greenhouse no publica salario estructurado.
                SalaryMin = null,
                SalaryMax = null,
                SalaryCurrency = null,
                SalaryPeriod = null,
                EmploymentType = null,
                // Sin fecha usable ⇒ FetchedAt, nunca una fecha inventada.
                PublishedAt = item.GetDate("first_published") ?? item.GetDate("updated_at") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // El link va al ATS del empleador: se puede abrir sin cuenta.
                HasDirectEmployerLink = !string.IsNullOrWhiteSpace(url)
            });
        }

        return results;
    }

    /// <summary>"job-boards" → "Job Boards": nombre legible cuando la API no dice la empresa.</summary>
    private static string Prettify(string board) =>
        string.Join(' ', board
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    private static IReadOnlyList<string> MergeTags(params IReadOnlyList<string>[] groups) =>
        groups.SelectMany(g => g)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
