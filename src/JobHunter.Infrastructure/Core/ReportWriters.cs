using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Escritores de reportes en español. Todos comparten el mismo contenido (resumen, tabla de fuentes y
/// una ficha por aviso) y sólo cambia el formato de salida.
/// </summary>
public abstract class ReportWriterBase : IReportWriter
{
    /// <summary>Cultura fija: los reportes no cambian según la máquina que los genera.</summary>
    protected static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-AR");

    public abstract string Extension { get; }

    public abstract Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default);

    // ---------------------------------------------------------------- datos compartidos

    protected static string ScoreLabel(MatchScore score) => $"{score.Total}/100 · {VerdictText(score.Verdict)}";

    protected static string VerdictText(FitVerdict verdict) => verdict switch
    {
        FitVerdict.StrongFit => "Encaje fuerte",
        FitVerdict.GoodFit => "Buen encaje",
        FitVerdict.Stretch => "Alcance posible",
        _ => "Descartar"
    };

    protected static string VerdictCssClass(FitVerdict verdict) => verdict switch
    {
        FitVerdict.StrongFit => "strong",
        FitVerdict.GoodFit => "good",
        FitVerdict.Stretch => "stretch",
        _ => "skip"
    };

    protected static string RemoteText(JobPosting job)
    {
        if (!job.IsRemote) return "No";
        var scope = job.RemoteScope == RemoteScope.Unknown ? "sin alcance declarado" : job.RemoteScope.ToString();
        return $"Sí · {scope}";
    }

    protected static string RegionsText(JobPosting job) =>
        job.Regions.Count == 0 ? "—" : string.Join(", ", job.Regions);

    protected static string SeniorityText(JobPosting job) => job.Seniority switch
    {
        SeniorityLevel.Unknown => "Sin especificar",
        SeniorityLevel.Intern => "Pasante",
        SeniorityLevel.Junior => "Junior",
        SeniorityLevel.Mid => "Mid",
        SeniorityLevel.Senior => "Senior",
        SeniorityLevel.Staff => "Staff",
        SeniorityLevel.Lead => "Lead",
        _ => "Sin especificar"
    };

    /// <summary>
    /// Salario o "—" si la fuente no lo publicó (nunca se inventa). Se formatea con cultura fija
    /// es-AR para que el reporte no cambie según la máquina que lo genera.
    /// </summary>
    protected static string SalaryText(JobPosting job)
    {
        if (job.SalaryMin is null && job.SalaryMax is null) return "—";

        var currency = string.IsNullOrWhiteSpace(job.SalaryCurrency) ? "" : job.SalaryCurrency + " ";
        var period = string.IsNullOrWhiteSpace(job.SalaryPeriod) ? "" : $" / {job.SalaryPeriod}";

        var range = job.SalaryMin is null
            ? $"≤ {FormatAmount(job.SalaryMax!.Value)}"
            : job.SalaryMax is null
                ? $"{FormatAmount(job.SalaryMin.Value)}+"
                : $"{FormatAmount(job.SalaryMin.Value)}–{FormatAmount(job.SalaryMax.Value)}";

        return $"{currency}{range}{period}".Trim();
    }

    private static string FormatAmount(decimal value) =>
        value.ToString("N0", Culture);

    protected static string PublishedText(JobPosting job) =>
        job.PublishedAt == default
            ? "—"
            : job.PublishedAt.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected static string MatchedSkillsText(MatchScore score) =>
        score.MatchedSkills.Count == 0 ? "—" : string.Join(", ", score.MatchedSkills);

    protected static string MissingSkillsText(MatchScore score) =>
        score.MissingSkills.Count == 0 ? "—" : string.Join(", ", score.MissingSkills);

    protected static string GeneratedAtText(SearchReport report) =>
        report.GeneratedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    protected static int TotalEvaluated(SearchReport report) => report.Jobs.Count;

    /// <summary>Resumen numérico del reporte: total, elegibles, StrongFit y descartados.</summary>
    protected readonly record struct Summary(int Total, int Eligible, int StrongFit, int Discarded)
    {
        public static Summary From(SearchReport report) =>
            new(report.Jobs.Count, report.EligibleCount, report.StrongFitCount, report.DiscardedCount);
    }
}

/// <summary>Reporte Markdown: legible en consola, en GitHub o al abrirlo como texto.</summary>
public sealed class MarkdownReportWriter : ReportWriterBase
{
    public override string Extension => ".md";

    public override async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(target);

        var summary = Summary.From(report);
        var builder = new StringBuilder();

        builder.AppendLine("# JobHunter — Reporte de búsqueda remota");
        builder.AppendLine();
        builder.AppendLine($"Generado: {GeneratedAtText(report)}");
        builder.AppendLine($"Perfil: {Escape(report.Profile.Name)} — {Escape(report.Profile.Headline)}");
        builder.AppendLine($"Ubicación: {Escape(report.Profile.Location)} · {Escape(report.Profile.TimeZoneId)}");
        builder.AppendLine();

        builder.AppendLine("## Resumen");
        builder.AppendLine();
        builder.AppendLine("| Métrica | Valor |");
        builder.AppendLine("| --- | --- |");
        builder.AppendLine($"| Avisos evaluados | {summary.Total} |");
        builder.AppendLine($"| Elegibles (remoto + región) | {summary.Eligible} |");
        builder.AppendLine($"| Encaje fuerte (≥80) | {summary.StrongFit} |");
        builder.AppendLine($"| Descartados | {summary.Discarded} |");
        builder.AppendLine();

        builder.AppendLine("## Fuentes");
        builder.AppendLine();
        builder.AppendLine("| Fuente | Encontrados | Estado |");
        builder.AppendLine("| --- | --- | --- |");
        if (report.Sources.Count == 0)
        {
            builder.AppendLine("| — | 0 | Sin fuentes consultadas |");
        }
        else
        {
            foreach (var source in report.Sources)
            {
                var status = source.Ok
                    ? "OK"
                    : $"Error: {Escape(source.Error ?? "desconocido").Replace("|", "\\|")}";
                builder.AppendLine($"| {Escape(source.Source)} | {source.Found} | {status} |");
            }
        }
        builder.AppendLine();

        builder.AppendLine("## Avisos");
        builder.AppendLine();

        if (report.Jobs.Count == 0)
        {
            builder.AppendLine("_Sin avisos para mostrar con los filtros actuales._");
        }

        for (var index = 0; index < report.Jobs.Count; index++)
        {
            var scored = report.Jobs[index];
            var job = scored.Job;
            var score = scored.Score;

            builder.AppendLine($"### {index + 1}. {Escape(job.Title)} — {Escape(job.Company)}");
            builder.AppendLine();
            builder.AppendLine($"- **Puntaje:** {ScoreLabel(score)}");
            builder.AppendLine($"- **Remoto:** {RemoteText(job)}");
            builder.AppendLine($"- **Regiones:** {Escape(RegionsText(job))}");
            builder.AppendLine($"- **Seniority:** {SeniorityText(job)}");
            builder.AppendLine($"- **Salario:** {Escape(SalaryText(job))}");
            builder.AppendLine($"- **Publicado:** {PublishedText(job)}");
            builder.AppendLine($"- **Skills matcheadas:** {Escape(MatchedSkillsText(score))}");

            if (score.MissingSkills.Count > 0)
                builder.AppendLine($"- **Skills ausentes:** {Escape(MissingSkillsText(score))}");

            builder.AppendLine($"- **Fuente:** {Escape(job.Source)}");
            builder.AppendLine($"- **Link:** {Link(job.Url)}");
            builder.AppendLine();
        }

        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine(
            "Puntaje: skills 40 · título/rol 20 · remoto y región 15 · seniority 10 · frescura 15. " +
            "Sin salario o fecha publicados por la fuente, el campo queda en «—».");

        await WriteTextAsync(builder.ToString(), target, ct).ConfigureAwait(false);
    }

    /// <summary>Escribe texto UTF-8 sin BOM, recortando el stream para que reescribir un archivo no deje basura.</summary>
    internal static async Task WriteTextAsync(string text, Stream target, CancellationToken ct)
    {
        if (target.CanSeek)
        {
            target.SetLength(0);
            target.Position = 0;
        }

        await using var writer = new StreamWriter(target, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        await writer.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
        await writer.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Link(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
            ? $"[{Escape(url)}]({url})"
            : Escape(url);

    /// <summary>
    /// Escapa lo mínimo para Markdown: los caracteres de tabla y de formato que romperían el layout.
    /// El contenido viene de fuentes de terceros, así que no se confía en nada.
    /// </summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "—";

        var builder = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '|': builder.Append("\\|"); break;
                case '*': builder.Append("\\*"); break;
                case '_': builder.Append("\\_"); break;
                case '`': builder.Append("\\`"); break;
                case '[': builder.Append("\\["); break;
                case ']': builder.Append("\\]"); break;
                case '<': builder.Append("&lt;"); break;
                case '>': builder.Append("&gt;"); break;
                case '\r': break;
                case '\n': builder.Append(' '); break;
                default: builder.Append(ch); break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>Reporte HTML autocontenido: CSS inline, responsive y con escapado estricto de datos de terceros.</summary>
public sealed class HtmlReportWriter : ReportWriterBase
{
    public override string Extension => ".html";

    public override async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(target);

        var summary = Summary.From(report);
        var builder = new StringBuilder();
        var profile = report.Profile;

        builder.Append("""
            <!DOCTYPE html>
            <html lang="es">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>JobHunter — Reporte de búsqueda remota</title>
            <style>
            :root{--bg:#0f172a;--card:#ffffff;--ink:#111827;--muted:#5b6478;--line:#e5e7eb;--accent:#1d4ed8;--strong:#047857;--good:#1d4ed8;--stretch:#b45309;--skip:#6b7280}
            *{box-sizing:border-box}
            body{margin:0;padding:24px 16px 56px;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,Helvetica,Arial,sans-serif;background:#f4f6fb;color:var(--ink);line-height:1.55}
            .wrap{max-width:960px;margin:0 auto}
            header{background:linear-gradient(135deg,#111827,#1e3a8a);color:#fff;padding:28px;border-radius:14px;margin-bottom:20px}
            header h1{margin:0 0 6px;font-size:1.6rem}
            header p{margin:2px 0;color:#c7d2fe;font-size:.92rem}
            section{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:20px;margin-bottom:20px}
            h2{font-size:1.1rem;margin:0 0 14px;text-transform:uppercase;letter-spacing:.06em;color:var(--muted)}
            .stats{display:grid;grid-template-columns:repeat(auto-fit,minmax(140px,1fr));gap:12px}
            .stat{border:1px solid var(--line);border-radius:10px;padding:14px;background:#fafbff}
            .stat b{display:block;font-size:1.7rem;line-height:1.1}
            .stat span{color:var(--muted);font-size:.82rem;text-transform:uppercase;letter-spacing:.05em}
            table{width:100%;border-collapse:collapse;font-size:.9rem}
            th,td{text-align:left;padding:8px 10px;border-bottom:1px solid var(--line);vertical-align:top}
            th{background:#f7f8fc;font-size:.78rem;text-transform:uppercase;letter-spacing:.05em;color:var(--muted)}
            .job{border:1px solid var(--line);border-radius:12px;padding:16px;margin-bottom:14px}
            .job h3{margin:0 0 4px;font-size:1.05rem}
            .job .company{color:var(--muted);font-size:.9rem;margin-bottom:10px}
            .badge{display:inline-block;padding:3px 10px;border-radius:999px;color:#fff;font-size:.78rem;font-weight:600;letter-spacing:.03em}
            .badge.strong{background:var(--strong)}.badge.good{background:var(--good)}.badge.stretch{background:var(--stretch)}.badge.skip{background:var(--skip)}
            .score{font-weight:700;font-size:1.05rem;margin-right:8px}
            dl{display:grid;grid-template-columns:150px 1fr;gap:6px 12px;margin:12px 0 0;font-size:.9rem}
            dt{color:var(--muted)}
            dd{margin:0;overflow-wrap:anywhere}
            a{color:var(--accent)}
            .rubric{font-size:.82rem;color:var(--muted)}
            @media (max-width:600px){dl{grid-template-columns:1fr}dt{margin-top:6px}}
            </style>
            </head>
            <body>
            <div class="wrap">
            """);

        builder.Append("<header>");
        builder.Append("<h1>JobHunter — Reporte de búsqueda remota</h1>");
        builder.Append($"<p>Generado: {E(GeneratedAtText(report))}</p>");
        builder.Append($"<p>Perfil: {E(profile.Name)} — {E(profile.Headline)}</p>");
        builder.Append($"<p>Ubicación: {E(profile.Location)} · {E(profile.TimeZoneId)}</p>");
        builder.Append("</header>");

        builder.Append("<section><h2>Resumen</h2><div class=\"stats\">");
        AppendStat(builder, summary.Total, "Avisos evaluados");
        AppendStat(builder, summary.Eligible, "Elegibles");
        AppendStat(builder, summary.StrongFit, "Encaje fuerte");
        AppendStat(builder, summary.Discarded, "Descartados");
        builder.Append("</div></section>");

        builder.Append("<section><h2>Fuentes</h2><table><thead><tr><th>Fuente</th><th>Encontrados</th><th>Estado</th></tr></thead><tbody>");
        if (report.Sources.Count == 0)
        {
            builder.Append("<tr><td colspan=\"3\">Sin fuentes consultadas.</td></tr>");
        }
        else
        {
            foreach (var source in report.Sources)
            {
                var status = source.Ok ? "OK" : $"Error: {E(source.Error ?? "desconocido")}";
                builder.Append($"<tr><td>{E(source.Source)}</td><td>{source.Found}</td><td>{status}</td></tr>");
            }
        }
        builder.Append("</tbody></table></section>");

        builder.Append("<section><h2>Avisos</h2>");
        if (report.Jobs.Count == 0)
            builder.Append("<p>Sin avisos para mostrar con los filtros actuales.</p>");

        foreach (var scored in report.Jobs)
        {
            var job = scored.Job;
            var score = scored.Score;

            builder.Append("<article class=\"job\">");
            builder.Append($"<h3>{E(job.Title)}</h3>");
            builder.Append($"<div class=\"company\">{E(job.Company)} · {E(job.Source)}</div>");
            builder.Append($"<div><span class=\"score\">{score.Total}/100</span>");
            builder.Append($"<span class=\"badge {VerdictCssClass(score.Verdict)}\">{E(VerdictText(score.Verdict))}</span></div>");

            builder.Append("<dl>");
            AppendRow(builder, "Remoto", RemoteText(job));
            AppendRow(builder, "Regiones", RegionsText(job));
            AppendRow(builder, "Seniority", SeniorityText(job));
            AppendRow(builder, "Salario", SalaryText(job));
            AppendRow(builder, "Publicado", PublishedText(job));
            AppendRow(builder, "Skills matcheadas", MatchedSkillsText(score));
            if (score.MissingSkills.Count > 0)
                AppendRow(builder, "Skills ausentes", MissingSkillsText(score));
            builder.Append($"<dt>Link</dt><dd>{SafeLink(job.Url)}</dd>");
            builder.Append("</dl>");
            builder.Append("</article>");
        }

        builder.Append("</section>");
        builder.Append(
            "<p class=\"rubric\">Puntaje: skills 40 · título/rol 20 · remoto y región 15 · seniority 10 · frescura 15. " +
            "Sin salario o fecha publicados por la fuente, el campo queda en «—».</p>");
        builder.Append("</div></body></html>");

        await MarkdownReportWriter.WriteTextAsync(builder.ToString(), target, ct).ConfigureAwait(false);
    }

    private static void AppendStat(StringBuilder builder, int value, string label) =>
        builder.Append($"<div class=\"stat\"><b>{value}</b><span>{E(label)}</span></div>");

    private static void AppendRow(StringBuilder builder, string label, string value) =>
        builder.Append($"<dt>{E(label)}</dt><dd>{E(value)}</dd>");

    /// <summary>Escapado HTML estricto. Datos de terceros nunca se inyectan como markup.</summary>
    public static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>Sólo se emite un &lt;a&gt; si la URL es http(s) absoluta; si no, se muestra como texto.</summary>
    public static string SafeLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "—";

        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            return $"<a href=\"{E(parsed.AbsoluteUri)}\" rel=\"noopener noreferrer nofollow\" target=\"_blank\">" +
                   $"{E(url)}</a>";
        }

        return E(url);
    }
}

/// <summary>Reporte JSON: el <see cref="SearchReport"/> completo serializado en camelCase.</summary>
public sealed class JsonReportWriter : IReportWriter
{
    private readonly JsonSerializerOptions _options;

    public JsonReportWriter()
        : this(null)
    {
    }

    public JsonReportWriter(JsonSerializerOptions? options)
        => _options = options ?? new JsonSerializerOptions(JobHunterJson.Contract)
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

    public string Extension => ".json";

    public async Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(target);

        if (target.CanSeek)
        {
            target.SetLength(0);
            target.Position = 0;
        }

        await JsonSerializer.SerializeAsync(target, report, _options, ct).ConfigureAwait(false);
    }
}
