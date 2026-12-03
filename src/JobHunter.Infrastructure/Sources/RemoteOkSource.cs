using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// RemoteOK — <c>GET https://remoteok.com/api</c>.
///
/// <b>Exige un User-Agent de navegador</b>: sin UA la API responde 403 o un array vacío.
/// Devuelve un <b>array</b> cuyo primer elemento es un objeto legal
/// (<c>{"last_updated","legal"}</c>) y se descarta: si el elemento no tiene <c>id</c>/<c>position</c>,
/// no es un aviso.
///
/// Esquema por aviso (verificado 2026-12-02): <c>{"id","slug","company","position","tags":[],
/// "location","salary_min","salary_max","date","url","description","apply_url"}</c>.
/// El feed es sólo remoto ⇒ se asume <c>IsRemote=true</c>, pero la ubicación (<c>"US Only"</c>,
/// <c>"Latin America"</c>, <c>"Europe"</c>…) fija la región.
/// </summary>
public sealed class RemoteOkSource : IJobSource
{
    private const string ApiUrl = "https://remoteok.com/api";

    /// <summary>UA de navegador: sin esto la API bloquea o devuelve vacío.</summary>
    internal const string BrowserUserAgent =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private readonly JobSourceHttp _http;
    private readonly JobSourceOptions _options;
    private readonly ILogger<RemoteOkSource> _logger;

    public RemoteOkSource(
        JobSourceOptions options,
        ILogger<RemoteOkSource>? logger = null,
        JobSourceHttp? http = null)
    {
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger<RemoteOkSource>.Instance;
        _http = http ?? new JobSourceHttp(Name, _options, _logger);
    }

    public string Name => "RemoteOK";

    public async Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default)
    {
        using var doc = await _http.GetJsonAsync(ApiUrl, BrowserUserAgent, ct).ConfigureAwait(false);
        if (doc is null)
        {
            _logger.LogWarning("RemoteOK: sin respuesta utilizable (posible bloqueo por User-Agent).");
            return [];
        }

        var jobs = Parse(doc.RootElement);
        _logger.LogInformation("RemoteOK: {Count} avisos remotos.", jobs.Count);
        return jobs.Take(_options.MaxPerSource).ToList();
    }

    /// <summary>Parser puro (sin red): expuesto para los tests con fixtures locales.</summary>
    public IReadOnlyList<JobPosting> Parse(JsonElement root)
    {
        var fetchedAt = DateTimeOffset.UtcNow;
        var results = new List<JobPosting>();

        // La raíz es un array; el primer elemento es el aviso legal y no tiene id/position.
        foreach (var item in JsonSafe.Enumerate(root))
        {
            var externalId = item.GetString("id") ?? item.GetString("slug");
            var title = item.GetString("position") ?? item.GetString("title");

            // Elemento legal/notice (o basura): no es un aviso.
            if (string.IsNullOrWhiteSpace(externalId) || string.IsNullOrWhiteSpace(title)) continue;

            var description = RemoteClassifier.ToPlainText(item.GetString("description"));
            var location = item.GetString("location");

            var verdict = RemoteClassifier.Classify(
                title,
                location,
                description,
                jobLevel: null,
                sourceSaysRemote: true); // feed sólo remoto

            results.Add(new JobPosting
            {
                Id = SourceIds.Create(Name, externalId),
                Source = Name,
                ExternalId = externalId,
                Title = title.Trim(),
                Company = item.GetString("company")?.Trim() ?? "—",
                Url = item.GetString("apply_url")?.Trim() is { Length: > 0 } apply
                    ? apply
                    : item.GetString("url")?.Trim() is { Length: > 0 } url
                        ? url
                        : $"https://remoteok.com/remote-jobs/{externalId}",
                DescriptionText = SourceText.Truncate(description.Length == 0 ? null : description),
                LocationRestriction = location,
                Regions = verdict.Regions,
                IsRemote = verdict.IsRemote,
                RemoteScope = verdict.Scope,
                Seniority = verdict.Seniority,
                Tags = item.GetStrings("tags").Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                // salary_* viene en 0 cuando la fuente no publica salario ⇒ null, nunca un 0 inventado.
                SalaryMin = ZeroToNull(item.GetDecimal("salary_min")),
                SalaryMax = ZeroToNull(item.GetDecimal("salary_max")),
                SalaryCurrency = "USD", // RemoteOK expone montos anuales en USD sin campo de moneda.
                SalaryPeriod = "yearly",
                EmploymentType = null,
                // date es ISO con offset; si falta se usa epoch. Sin fecha ⇒ FetchedAt (no se inventa).
                PublishedAt = item.GetDate("date") ?? item.GetDate("epoch") ?? fetchedAt,
                FetchedAt = fetchedAt,
                // La API no expone el link del empleador (`apply_url` apunta a remoteOK.com) y la
                // página de la oferta está detrás de una suscripción premium.
                HasDirectEmployerLink = false
            });
        }

        return results;
    }

    private static decimal? ZeroToNull(decimal? value) => value is > 0 ? value : null;
}
