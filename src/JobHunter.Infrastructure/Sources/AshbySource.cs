using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Empleadores con Ashby — <c>GET https://api.ashbyhq.com/posting-api/job-board/{board}</c>.
///
/// Igual que Greenhouse, es el ATS del empleador: <c>jobUrl</c>/<c>applyUrl</c> abren la oferta
/// directa, sin registro ni pago.
///
/// Esquema (verificado 2026-12-02): <c>{"jobs":[{"id","title","department","team",
/// "employmentType","location","secondaryLocations":[{"location"}],"publishedAt","isRemote",
/// "workplaceType","jobUrl","applyUrl","descriptionPlain","descriptionHtml"}]}</c>.
///
/// <c>isRemote</c> y <c>workplaceType</c> son señales estructuradas: se aceptan sólo remotas y se
/// descarta explícitamente lo híbrido/en oficina. Además se ubica cada sede secundaria para que la
/// región salga de la lista completa de lugares, no sólo del principal.
/// </summary>
public sealed class AshbySource : IJobSource
{
    private const string BaseUrl = "https://api.ashbyhq.com/posting-api/job-board";

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<AshbySource> _logger;

    public AshbySource(
        JobSourceOptions options,
        ILogger<AshbySource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<AshbySource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Ashby";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);

        foreach (var board in _options.AshbyBoards)
        {
            ct.ThrowIfCancellationRequested();
            if (byId.Count >= _options.MaxPerSource) break;
            if (string.IsNullOrWhiteSpace(board)) continue;

            var url = $"{BaseUrl}/{Uri.EscapeDataString(board.Trim())}";
            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) continue;

            foreach (var job in Parse(doc.RootElement, board.Trim()))
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }
        }

        _logger.LogInformation("Ashby: {Count} avisos remotos con link directo.", byId.Count);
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
            var externalId = item.GetString("id");
            var title = item.GetString("title");
            if (string.IsNullOrWhiteSpace(externalId) || string.IsNullOrWhiteSpace(title)) continue;

            // Señal estructurada primero: isRemote + workplaceType manda sobre cualquier texto.
            var workplace = item.GetString("workplaceType")?.Trim();
            var declaredRemote = item.GetBool("isRemote") is true;
            if (!declaredRemote) continue;
            if (workplace is not null && workplace.Equals("Onsite", StringComparison.OrdinalIgnoreCase))
                continue;

            var places = new List<string>();
            if (item.GetString("location") is { Length: > 0 } primary) places.Add(primary);
            // secondaryLocations es un ARRAY de objetos {"location": "..."} (no un objeto).
            if (JsonSafe.TryGetProperty(item, "secondaryLocations", out var secondary))
            {
                foreach (var entry in JsonSafe.Enumerate(secondary))
                {
                    var name = entry.GetString("location");
                    if (!string.IsNullOrWhiteSpace(name)) places.Add(name.Trim());
                }
            }

            var location = places.Count == 0 ? null : string.Join("; ", places);
            var description = item.GetString("descriptionPlain") ?? RemoteClassifier.ToPlainText(item.GetString("descriptionHtml"));

            var verdict = RemoteClassifier.Classify(
                title,
                location,
                description,
                jobLevel: null,
                // El board ya declara la vacante como remota.
                sourceSaysRemote: true);

            // workplaceType "Hybrid" en el texto descalifica: el radar es 100% remoto.
            if (!verdict.IsRemote) continue;
            if (workplace is not null && workplace.Equals("Hybrid", StringComparison.OrdinalIgnoreCase))
                continue;

            var url = item.GetString("jobUrl")?.Trim() ?? item.GetString("applyUrl")?.Trim();

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = Prettify(board),
                Url = string.IsNullOrWhiteSpace(url)
                    ? $"https://jobs.ashbyhq.com/{board}"
                    : url,
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = location,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = MergeTags(item.GetStrings("department"), item.GetStrings("team")),
                // Ashby no publica salario estructurado en el job board.
                SalaryMin = null,
                SalaryMax = null,
                SalaryCurrency = null,
                SalaryPeriod = null,
                EmploymentType = item.GetString("employmentType"),
                PublishedAt = item.GetDate("publishedAt") ?? fetchedAt,
                FetchedAt = fetchedAt,
                HasDirectEmployerLink = !string.IsNullOrWhiteSpace(url)
            });
        }

        return results;
    }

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
