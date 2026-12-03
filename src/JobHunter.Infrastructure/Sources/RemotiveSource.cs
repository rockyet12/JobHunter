using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Remotive — <c>GET https://remotive.com/api/remote-jobs?category=software-dev&amp;limit=100</c>
/// (y también <c>?search=c%23</c>).
///
/// Esquema (verificado 2026-12-02): <c>{"job-count":N,"jobs":[{"id","url","title","company_name",
/// "candidate_required_location","salary","description","publication_date","tags":[],"job_type"}]}</c>.
///
/// La API <b>no</b> filtra por país ni aplica <c>search</c> al listado por categoría: la elegibilidad
/// geográfica se decide acá, clasificando <c>candidate_required_location</c> + descripción.
/// Requiere atribución a Remotive y link al aviso original (la UI se encarga).
/// </summary>
public sealed class RemotiveSource : IJobSource
{
    private const string CategoryUrl =
        "https://remotive.com/api/remote-jobs?category=software-dev&limit=100";

    /// <summary>"c#" url-encoded. Complementa la categoría con búsqueda por stack.</summary>
    private const string SearchUrl =
        "https://remotive.com/api/remote-jobs?search=c%23&limit=100";

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<RemotiveSource> _logger;

    public RemotiveSource(
        JobSourceOptions options,
        ILogger<RemotiveSource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<RemotiveSource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Remotive";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);
        var urls = new[] { CategoryUrl, SearchUrl };

        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();

            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) continue; // se loguea en JobSourceHttp; seguimos con la otra consulta

            var parsed = Parse(doc.RootElement);
            foreach (var job in parsed)
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }

            if (byId.Count >= _options.MaxPerSource) break;
        }

        _logger.LogInformation("Remotive: {Count} avisos remotos.", byId.Count);
        return byId.Values.Take(_options.MaxPerSource).ToList();
    }

    /// <summary>Parser puro (sin red): expuesto para los tests con fixtures locales.</summary>
    public IReadOnlyList<JobPosting> Parse(JsonElement root)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var results = new List<JobPosting>();

        foreach (var item in root.GetObjectItems("jobs"))
        {
            var externalId = item.GetString("id");
            if (string.IsNullOrWhiteSpace(externalId)) continue;

            var title = item.GetString("title");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var descriptionHtml = item.GetString("description");
            var description = RemoteClassifier.ToPlainText(descriptionHtml);
            var location = item.GetString("candidate_required_location");
            var url = NormalizeUrl(item.GetString("url") ?? item.GetString("company_logo_url"));

            var verdict = RemoteClassifier.Classify(
                title,
                location,
                description,
                jobLevel: null,
                // Remotive publica sólo remotos: si el texto no lo repite, igual lo es.
                sourceSaysRemote: true);

            var (salaryMin, salaryMax) = ParseSalary(item.GetString("salary"));

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = item.GetString("company_name")?.Trim() ?? "—",
                Url = url ?? $"https://remotive.com/remote-jobs/{externalId}",
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = location,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = item.GetStrings("tags").Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                SalaryMin = salaryMin,
                SalaryMax = salaryMax,
                SalaryCurrency = GuessSalaryCurrency(item.GetString("salary")),
                SalaryPeriod = GuessSalaryPeriod(item.GetString("salary")),
                EmploymentType = item.GetString("job_type"),
                // publication_date viene ISO (a veces sin offset: se asume UTC). Sin fecha ⇒ FetchedAt,
                // marcado para no inventar un dato: la fuente no expone la fecha real.
                PublishedAt = item.GetDate("publication_date") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // `url` apunta a remotive.com; no expone el link del empleador.
                HasDirectEmployerLink = false
            });
        }

        return results;
    }

    private static string? NormalizeUrl(string? url) =>
        string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? null
            : url.Trim();

    /// <summary>Remotive expone un único string de salario ("$3.5k–$5k/month", "$57K - $67K", "").</summary>
    internal static (decimal? Min, decimal? Max) ParseSalary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);

        var numbers = SalaryNumber.Matches(raw);
        if (numbers.Count == 0) return (null, null);

        var values = new List<decimal>();
        foreach (System.Text.RegularExpressions.Match match in numbers)
        {
            var value = SalaryNumberValue(match.Value);
            if (value is not null) values.Add(value.Value);
        }

        if (values.Count == 0) return (null, null);
        if (values.Count == 1)
        {
            // "From $60k": un único valor es un piso, no un rango.
            return raw.Contains("up to", StringComparison.OrdinalIgnoreCase)
                ? (null, values[0])
                : (values[0], null);
        }

        return (values.Min(), values.Max());
    }

    internal static string? GuessSalaryCurrency(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Contains('€') || raw.Contains("EUR", StringComparison.OrdinalIgnoreCase)) return "EUR";
        if (raw.Contains('£') || raw.Contains("GBP", StringComparison.OrdinalIgnoreCase)) return "GBP";
        if (raw.Contains('$') || raw.Contains("USD", StringComparison.OrdinalIgnoreCase)) return "USD";
        return null;
    }

    internal static string? GuessSalaryPeriod(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.ToLowerInvariant();
        if (text.Contains("hour") || text.Contains("/hr") || text.Contains("/h ")) return "hourly";
        if (text.Contains("day") || text.Contains("/day")) return "daily";
        if (text.Contains("week") || text.Contains("/wk")) return "weekly";
        if (text.Contains("month") || text.Contains("/mo")) return "monthly";
        if (text.Contains("year") || text.Contains("annum") || text.Contains("/yr") || text.Contains("k/")) return "yearly";
        return null;
    }

    private static decimal? SalaryNumberValue(string token)
    {
        // Acepta "3.5k", "57K", "120000", "1,200".
        var cleaned = token.Replace(",", "").Replace(" ", "");
        var multiplier = 1m;
        if (cleaned.EndsWith('k') || cleaned.EndsWith('K'))
        {
            multiplier = 1000m;
            cleaned = cleaned[..^1];
        }

        return decimal.TryParse(cleaned, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value * multiplier
            : null;
    }

    private static readonly System.Text.RegularExpressions.Regex SalaryNumber = new(
        @"\d[\d.,]*\s?[kK]?",
        System.Text.RegularExpressions.RegexOptions.Compiled);
}
