using System.Text;
using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobHunter.Web.Composition;

/// <summary>
/// Implementaciones de reserva MÍNIMAS, registradas sólo con <c>TryAdd</c>: si la infraestructura
/// real ya expuso el servicio, éste nunca se reemplaza. Su único objetivo es que la Web arranque y
/// responda honestamente (sin datos inventados) mientras los módulos de infraestructura no estén
/// disponibles.
/// </summary>
public static class ServiceFallbacks
{
    public static void Register(
        IServiceCollection services,
        IConfiguration configuration,
        JobSourceOptions sourceOptions,
        ICollection<string> log)
    {
        var added = new List<string>();

        if (!services.Any(d => d.ServiceType == typeof(SearchOptions)))
        {
            services.TryAddSingleton(new SearchOptions
            {
                MinScore = configuration.GetValue("JobHunter:MinScore", 45),
                MaxResults = configuration.GetValue("JobHunter:MaxResults", 40),
                RequiredRegions = ["Worldwide", "LATAM", "Americas", "Argentina", "Brazil"],
                RemoteOnly = true
            });
            added.Add(nameof(SearchOptions));
        }

        if (!services.Any(d => d.ServiceType == typeof(IJobStore)))
        {
            services.TryAddSingleton<IJobStore, EmptyJobStore>();
            added.Add("IJobStore (vacío)");
        }

        if (!services.Any(d => d.ServiceType == typeof(IProfileProvider)))
        {
            services.TryAddSingleton<IProfileProvider, MissingProfileProvider>();
            added.Add("IProfileProvider (sin perfil)");
        }

        if (!services.Any(d => d.ServiceType == typeof(IMatchScorer)))
        {
            services.TryAddSingleton<IMatchScorer, ConservativeMatchScorer>();
            added.Add("IMatchScorer (conservador)");
        }

        log.Add(added.Count == 0
            ? "No hizo falta ningún servicio de reserva."
            : "Servicios de reserva registrados: " + string.Join(", ", added) + ".");
    }

    /// <summary>Almacén vacío: nunca inventa empleos, siempre responde lista vacía.</summary>
    private sealed class EmptyJobStore : IJobStore
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<int> UpsertAsync(IEnumerable<JobPosting> jobs, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyList<JobPosting>> GetRecentAsync(int limit = 500, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobPosting>>([]);
    }

    /// <summary>Sin extractor de perfil disponible: se informa 404 en lugar de inventar un perfil.</summary>
    private sealed class MissingProfileProvider : IProfileProvider
    {
        public string Describe() => "Perfil no disponible (extractor no registrado).";

        public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<CandidateProfile?>(null);
    }

    /// <summary>
    /// Scorer conservador: no puntúa, marca todo como no elegible. Evita que la UI muestre
    /// resultados con scores falsos mientras el scorer real no esté registrado.
    /// </summary>
    private sealed class ConservativeMatchScorer : IMatchScorer
    {
        public MatchScore Score(JobPosting job, CandidateProfile profile) => MatchScore.Empty();
    }
}

/// <summary>
/// Writers de reporte locales, usados sólo cuando el formato pedido no tiene writer registrado
/// por la infraestructura. Nunca se registran en DI: se instancian bajo demanda.
/// </summary>
public static class LocalReportWriters
{
    public static IReportWriter? For(string extension) => extension switch
    {
        ".md" => new MarkdownReportWriter(),
        ".html" => new HtmlReportWriter(),
        ".json" => new JsonReportWriter(),
        _ => null
    };

    private static string Verdict(FitVerdict verdict) => verdict switch
    {
        FitVerdict.StrongFit => "Encaje fuerte",
        FitVerdict.GoodFit => "Buen encaje",
        FitVerdict.Stretch => "Alcanzable",
        _ => "Descartado"
    };

    private static string Salary(JobPosting job) =>
        job.SalaryMax is null && job.SalaryMin is null ? "—" : job.SalaryDisplay;

    private static string Published(JobPosting job) =>
        job.PublishedAt == default ? "—" : job.PublishedAt.ToString("yyyy-MM-dd");

    private sealed class MarkdownReportWriter : IReportWriter
    {
        public string Extension => ".md";

        public async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Reporte de búsqueda — {report.Profile.Name}");
            sb.AppendLine();
            sb.AppendLine($"Generado: {report.GeneratedAt:yyyy-MM-dd HH:mm} UTC  ");
            sb.AppendLine($"Elegibles: {report.EligibleCount} · Descartados: {report.DiscardedCount} · Encaje fuerte: {report.StrongFitCount}");
            sb.AppendLine();

            if (report.Sources.Count > 0)
            {
                sb.AppendLine("## Fuentes");
                foreach (var source in report.Sources)
                    sb.AppendLine($"- {source.Source}: {(source.Ok ? $"{source.Found} avisos" : $"error — {source.Error}")}");
                sb.AppendLine();
            }

            if (report.Jobs.Count == 0)
            {
                sb.AppendLine("Sin resultados elegibles por ahora.");
            }
            else
            {
                sb.AppendLine("## Oportunidades");
                foreach (var scored in report.Jobs.OrderByDescending(s => s.Score.Total))
                {
                    var job = scored.Job;
                    sb.AppendLine($"### {job.Title} — {job.Company} ({scored.Score.Total}/100 · {Verdict(scored.Score.Verdict)})");
                    sb.AppendLine($"- Remoto: {job.RemoteScope} · Región: {(job.Regions.Count == 0 ? "—" : string.Join(", ", job.Regions))}");
                    sb.AppendLine($"- Seniority: {job.Seniority} · Salario: {Salary(job)} · Publicado: {Published(job)}");
                    if (scored.Score.MatchedSkills.Count > 0)
                        sb.AppendLine($"- Skills que coinciden: {string.Join(", ", scored.Score.MatchedSkills)}");
                    sb.AppendLine($"- Postularse: {job.Url}");
                    sb.AppendLine();
                }
            }

            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            await target.WriteAsync(bytes, ct);
        }
    }

    private sealed class HtmlReportWriter : IReportWriter
    {
        public string Extension => ".html";

        public async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
        {
            static string E(string? value) => System.Net.WebUtility.HtmlEncode(value ?? "");

            var sb = new StringBuilder();
            sb.AppendLine("<!doctype html><html lang=\"es\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.AppendLine($"<title>Reporte JobHunter — {E(report.Profile.Name)}</title>");
            sb.AppendLine("<style>body{font-family:system-ui,sans-serif;max-width:52rem;margin:2rem auto;padding:0 1rem;line-height:1.55;color:#111}article{border:1px solid #ddd;border-radius:12px;padding:1rem;margin:1rem 0}h1{font-size:1.6rem}.score{font-weight:700}</style>");
            sb.AppendLine("</head><body>");
            sb.AppendLine($"<h1>Reporte de búsqueda — {E(report.Profile.Name)}</h1>");
            sb.AppendLine($"<p>Generado: {report.GeneratedAt:yyyy-MM-dd HH:mm} UTC · Elegibles: {report.EligibleCount} · Descartados: {report.DiscardedCount}</p>");

            if (report.Jobs.Count == 0)
            {
                sb.AppendLine("<p>Sin resultados elegibles por ahora.</p>");
            }
            else
            {
                foreach (var scored in report.Jobs.OrderByDescending(s => s.Score.Total))
                {
                    var job = scored.Job;
                    sb.AppendLine("<article>");
                    sb.AppendLine($"<h2>{E(job.Title)} — {E(job.Company)}</h2>");
                    sb.AppendLine($"<p class=\"score\">{scored.Score.Total}/100 · {E(Verdict(scored.Score.Verdict))}</p>");
                    sb.AppendLine($"<p>Remoto: {E(job.RemoteScope.ToString())} · Región: {E(job.Regions.Count == 0 ? "—" : string.Join(", ", job.Regions))}</p>");
                    sb.AppendLine($"<p>Seniority: {E(job.Seniority.ToString())} · Salario: {E(Salary(job))} · Publicado: {E(Published(job))}</p>");
                    if (scored.Score.MatchedSkills.Count > 0)
                        sb.AppendLine($"<p>Skills: {E(string.Join(", ", scored.Score.MatchedSkills))}</p>");
                    sb.AppendLine($"<p><a href=\"{E(job.Url)}\" rel=\"noopener noreferrer\" target=\"_blank\">Postularse ↗</a></p>");
                    sb.AppendLine("</article>");
                }
            }

            sb.AppendLine("</body></html>");
            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            await target.WriteAsync(bytes, ct);
        }
    }

    private sealed class JsonReportWriter : IReportWriter
    {
        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        public string Extension => ".json";

        public async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
        {
            await JsonSerializer.SerializeAsync(target, report, Options, ct);
        }
    }
}
