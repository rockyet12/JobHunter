using System.Globalization;
using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Jobicy — <c>GET https://jobicy.com/api/v2/remote-jobs?count=50&amp;industry=engineering</c>
/// (opcional <c>&amp;geo=argentina|latam|brazil</c>).
///
/// Esquema (verificado 2026-12-02): <c>{"jobCount":N,"jobs":[{"id","url","jobTitle","companyName",
/// "jobGeo","jobLevel","jobType","jobIndustry":[],"jobExcerpt","jobDescription","pubDate",
/// "annualSalaryMin","annualSalaryMax","salaryCurrency","salaryPeriod"}]}</c>.
///
/// El feed es exclusivamente remoto ⇒ <c>IsRemote=true</c>. Los campos de salario reales que devuelve la
/// API son <c>salaryMin</c>/<c>salaryMax</c> (los <c>annualSalary*</c> documentados ya no vienen);
/// se aceptan ambos nombres.
/// </summary>
public sealed class JobicySource : IJobSource
{
    private const string BaseUrl = "https://jobicy.com/api/v2/remote-jobs";

    /// <summary>Geos que interesan al perfil: LATAM + Argentina + Brasil. Se consultan y deduplican.</summary>
    private static readonly string[] Geos = ["latam", "argentina", "brazil"];

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<JobicySource> _logger;

    public JobicySource(
        JobSourceOptions options,
        ILogger<JobicySource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<JobicySource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "Jobicy";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        var byId = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);

        // 1) engineering sin geo (feed general acotado) y 2) geos LATAM. Dedup por Id.
        foreach (var url in BuildUrls())
        {
            ct.ThrowIfCancellationRequested();
            if (byId.Count >= _options.MaxPerSource) break;

            using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
            if (doc is null) continue;

            foreach (var job in Parse(doc.RootElement))
            {
                byId.TryAdd(job.Id, job);
                if (byId.Count >= _options.MaxPerSource) break;
            }
        }

        _logger.LogInformation("Jobicy: {Count} avisos remotos.", byId.Count);
        return byId.Values.Take(_options.MaxPerSource).ToList();
    }

    internal static IEnumerable<string> BuildUrls()
    {
        yield return $"{BaseUrl}?count=50&industry=engineering";
        foreach (var geo in Geos)
            yield return $"{BaseUrl}?count=50&industry=engineering&geo={geo}";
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

            var title = item.GetString("jobTitle") ?? item.GetString("title");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var descriptionHtml = item.GetString("jobDescription") ?? item.GetString("jobExcerpt");
            var description = RemoteClassifier.ToPlainText(descriptionHtml);
            var geo = item.GetString("jobGeo");
            var jobLevel = item.GetString("jobLevel");

            // jobGeo trae uno o varios países ("LATAM,  Canada,  USA") o "Anywhere".
            var extraRegions = SplitGeo(geo);

            var verdict = RemoteClassifier.Classify(
                title,
                geo,
                description,
                jobLevel,
                sourceSaysRemote: true, // feed sólo remoto
                extraRegions: extraRegions);

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = item.GetString("companyName")?.Trim() ?? "—",
                Url = item.GetString("url")?.Trim() is { Length: > 0 } url
                    ? url
                    : $"https://jobicy.com/jobs/{externalId}",
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = geo,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = MergeTags(item.GetStrings("jobIndustry"), item.GetStrings("jobType")),
                // La API devuelve salaryMin/salaryMax (los annualSalary* documentados ya no vienen).
                SalaryMin = ZeroToNull(item.GetDecimal("salaryMin") ?? item.GetDecimal("annualSalaryMin")),
                SalaryMax = ZeroToNull(item.GetDecimal("salaryMax") ?? item.GetDecimal("annualSalaryMax")),
                SalaryCurrency = item.GetString("salaryCurrency"),
                SalaryPeriod = item.GetString("salaryPeriod"),
                EmploymentType = item.GetStrings("jobType").FirstOrDefault(),
                PublishedAt = item.GetDate("pubDate") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // `url` apunta a jobicy.com; la oferta del empleador está dentro, a veces tras registro.
                HasDirectEmployerLink = false
            });
        }

        return results;
    }

    /// <summary>"LATAM,  Canada,  USA" ⇒ ["LATAM","Canada","USA"]; "Anywhere" ⇒ ["Anywhere"].</summary>
    internal static IReadOnlyList<string> SplitGeo(string? geo) =>
        string.IsNullOrWhiteSpace(geo)
            ? []
            : geo.Split([',', ';', '/', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<string> MergeTags(params IReadOnlyList<string>[] groups) =>
        groups.SelectMany(g => g)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Algunas respuestas traen <c>0</c> en vez de null cuando no hay salario: no es un dato.</summary>
    private static decimal? ZeroToNull(decimal? value) => value is > 0 ? value : null;
}
