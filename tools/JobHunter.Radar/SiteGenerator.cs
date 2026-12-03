using System.Globalization;
using System.Net;
using System.Text;
using JobHunter.Domain;

namespace JobHunter.Radar;

/// <summary>
/// Genera el sitio estático del radar: una única página autocontenida (CSS y JS inline, sin
/// dependencias ni fuentes externas) lista para GitHub Pages.
///
/// Reglas que respeta:
/// <list type="bullet">
/// <item>Todo dato de terceros se escapa antes de entrar al HTML.</item>
/// <item>Ningún campo ausente se inventa: salario y fecha vacíos se muestran como «—».</item>
/// <item>Los enlaces sólo se emiten si son http(s) absolutas.</item>
/// <item>Sin resultados el día de hoy, se dice explícitamente en vez de dejar la página vacía.</item>
/// </list>
/// </summary>
public static class SiteGenerator
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("es-AR");

    public static async Task WriteAsync(
        SearchReport report,
        RadarOptions options,
        string outputDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(options);

        Directory.CreateDirectory(outputDirectory);

        var html = Render(report, options);
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "index.html"),
            html,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            ct).ConfigureAwait(false);

        // GitHub Pages: sin este archivo, se sirve el README y no el sitio.
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, ".nojekyll"),
            string.Empty,
            ct).ConfigureAwait(false);
    }

    public static string Render(SearchReport report, RadarOptions options)
    {
        var profile = report.Profile;
        var jobs = report.Jobs;
        var builder = new StringBuilder(64 * 1024);

        builder.Append($"""
            <!DOCTYPE html>
            <html lang="es">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <meta name="description" content="Radar de empleos 100% remotos para {E(profile.Name)}, actualizado automáticamente.">
            <title>JobHunter — Radar remoto</title>
            <link rel="icon" href="data:image/svg+xml,{Uri.EscapeDataString(FaviconSvg)}">
            <style>
            {Styles}
            </style>
            </head>
            <body>
            """);

        builder.Append("""
            <a class="skip" href="#avisos">Saltar a los avisos</a>
            <header class="hero">
              <div class="wrap">
                <div class="hero__top">
                  <p class="hero__brand">JobHunter<span class="dot">.</span></p>
                  <p class="hero__stamp" id="stamp">
            """);
        builder.Append(E(GeneratedText(report)));
        builder.Append("""
                  </p>
                </div>
                <h1 class="hero__title">Radar de empleos <span class="hero__accent">100% remotos</span></h1>
                <p class="hero__lede">
            """);
        builder.Append(E(profile.Name));
        builder.Append(" — ");
        builder.Append(E(profile.Headline));
        builder.Append("""
                </p>
                <div class="hero__stats" id="stats">
            """);
        AppendStat(builder, jobs.Count, "avisos hoy");
        AppendStat(builder, jobs.Count(j => j.Score.Verdict == FitVerdict.StrongFit), "encaje fuerte");
        AppendStat(builder, jobs.Count(j => j.Score.Verdict == FitVerdict.GoodFit), "buen encaje");
        AppendStat(builder, report.Sources.Count(s => s.Ok), "fuentes OK");
        builder.Append("""
                </div>
              </div>
            </header>

            <main class="wrap" id="avisos">
            """);

        AppendProfileStrip(builder, profile);
        AppendSources(builder, report);

        builder.Append("""
              <section class="results" aria-labelledby="avisos-title">
                <div class="results__head">
                  <h2 id="avisos-title">Avisos de hoy</h2>
                  <div class="chips" id="filters" role="group" aria-label="Filtrar por encaje">
            """);
        AppendFilterChip(builder, "all", "Todos", jobs.Count, selected: true);
        AppendFilterChip(builder, "direct", "Acceso directo", jobs.Count(j => j.Job.HasDirectEmployerLink));
        AppendFilterChip(builder, "StrongFit", "Encaje fuerte", jobs.Count(j => j.Score.Verdict == FitVerdict.StrongFit));
        AppendFilterChip(builder, "GoodFit", "Buen encaje", jobs.Count(j => j.Score.Verdict == FitVerdict.GoodFit));
        AppendFilterChip(builder, "Stretch", "Alcanzable", jobs.Count(j => j.Score.Verdict == FitVerdict.Stretch));
        builder.Append("""
                  </div>
                </div>
            """);

        if (jobs.Count == 0)
        {
            builder.Append("""
                <div class="empty">
                  <p class="empty__title">Hoy no hay avisos que superen el filtro</p>
                  <p class="empty__body">
                    Las fuentes remotas se consultaron, pero ningún aviso alcanzó el puntaje mínimo.
                    El radar vuelve a correr solo; mañana puede haber novedades.
                  </p>
                </div>
              </section>
            """);
        }
        else
        {
            builder.Append("""
                <ul class="jobs" id="jobs">
            """);

            foreach (var scored in jobs)
                AppendJob(builder, scored, report.GeneratedAt);

            builder.Append("""
                </ul>
                <p class="empty hidden" id="filtered-empty">Ningún aviso con ese filtro. Probá con «Todos».</p>
              </section>
            """);
        }

        builder.Append("""
            </main>

            <footer class="foot">
              <div class="wrap">
                <p>
                  Puntaje: skills 40 · título/rol 20 · remoto y región 15 · seniority 10 · frescura 15.
                  Sin salario o fecha publicados por la fuente, el campo queda en «—».
                </p>
            """);
        builder.Append($"<p class=\"foot__meta\">Actualizado {E(GeneratedText(report))} · ");
        builder.Append(E(string.Join(" · ", report.Sources.Select(s => $"{s.Source} ({s.Found})"))));
        builder.Append("""
                </p>
              </div>
            </footer>
            <script>
            """);
        builder.Append(Script);
        builder.Append("""
            </script>
            </body>
            </html>
            """);

        return builder.ToString();
    }

    // ---------------------------------------------------------------- bloques

    private static void AppendStat(StringBuilder builder, int value, string label)
    {
        builder.Append($"<div class=\"stat\"><b>{value.ToString(Culture)}</b><span>{E(label)}</span></div>");
    }

    private static void AppendProfileStrip(StringBuilder builder, CandidateProfile profile)
    {
        builder.Append("<section class=\"profile\" aria-label=\"Perfil usado para puntuar\">");
        builder.Append("<p class=\"profile__label\">Perfil de scoring</p>");
        builder.Append("<ul class=\"profile__meta\">");
        AppendMeta(builder, "Ubicación", profile.Location);
        AppendMeta(builder, "Experiencia", $"{profile.YearsExperience} años");
        AppendMeta(builder, "Zona horaria", profile.TimeZoneId);

        if (profile.GitHub is { } github)
            AppendMeta(builder, "GitHub", $"@{github.Login} · {github.Repositories.Count} repos");

        if (profile.LinkedIn is { } linkedin)
            AppendMeta(builder, "LinkedIn", linkedin.Headline ?? "perfil declarado");

        builder.Append("</ul>");

        var skills = profile.SkillGroups
            .Where(group => !IsSoftGroup(group.Title))
            .SelectMany(group => group.Items)
            .Take(18)
            .ToArray();

        if (skills.Length > 0)
        {
            builder.Append("<ul class=\"skills\" aria-label=\"Skills principales\">");
            foreach (var skill in skills)
                builder.Append($"<li>{E(skill)}</li>");
            builder.Append("</ul>");
        }

        builder.Append("</section>");
    }

    private static void AppendMeta(StringBuilder builder, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        builder.Append($"<li><span class=\"profile__k\">{E(label)}</span> {E(value)}</li>");
    }

    private static void AppendSources(StringBuilder builder, SearchReport report)
    {
        if (report.Sources.Count == 0) return;

        builder.Append("<section class=\"sources\" aria-label=\"Fuentes consultadas\"><ul>");
        foreach (var source in report.Sources)
        {
            var state = source.Ok ? "ok" : "error";
            var label = source.Ok ? $"{source.Found} avisos" : "sin respuesta";
            builder.Append($"<li class=\"source source--{state}\"><span class=\"source__name\">{E(source.Source)}</span>");
            builder.Append($"<span class=\"source__val\">{E(label)}</span></li>");
        }
        builder.Append("</ul></section>");
    }

    private static void AppendFilterChip(StringBuilder builder, string key, string label, int count, bool selected = false)
    {
        var active = selected ? " is-active" : string.Empty;
        var pressed = selected ? "true" : "false";
        builder.Append(
            $"<button type=\"button\" class=\"chip{active}\" data-filter=\"{key}\" aria-pressed=\"{pressed}\">" +
            $"{E(label)} <span class=\"chip__n\">{count.ToString(Culture)}</span></button>");
    }

    private static void AppendJob(StringBuilder builder, ScoredJob scored, DateTimeOffset now)
    {
        var job = scored.Job;
        var score = scored.Score;
        var verdict = VerdictKey(score.Verdict);

        builder.Append($"<li class=\"job job--{verdict}\" data-verdict=\"{E(verdict)}\" data-score=\"{score.Total}\" data-direct=\"{(job.HasDirectEmployerLink ? "1" : "0")}\">");
        builder.Append("<div class=\"job__head\">");
        builder.Append($"<div class=\"job__score\" aria-label=\"Puntaje {score.Total} de 100\"><b>{score.Total}</b><span>/100</span></div>");
        builder.Append("<div class=\"job__titles\">");
        builder.Append($"<h3 class=\"job__title\">{E(job.Title)}</h3>");
        builder.Append($"<p class=\"job__company\">{E(job.Company)}</p>");
        builder.Append("</div>");
        builder.Append($"<span class=\"tag tag--{verdict}\">{E(VerdictText(score.Verdict))}</span>");
        builder.Append("</div>");

        builder.Append("<ul class=\"job__facts\">");
        AppendFact(builder, "Región", job.Regions.Count == 0 ? "—" : string.Join(", ", job.Regions));
        AppendFact(builder, "Seniority", SeniorityText(job.Seniority));
        AppendFact(builder, "Salario", SalaryText(job));
        AppendFact(builder, "Publicado", PublishedText(job, now));
        builder.Append("</ul>");

        if (score.MatchedSkills.Count > 0)
        {
            builder.Append("<p class=\"job__skills\"><span>Coincide:</span> ");
            builder.Append(E(string.Join(", ", score.MatchedSkills.Take(8))));
            if (score.MatchedSkills.Count > 8) builder.Append($" +{score.MatchedSkills.Count - 8}");
            builder.Append("</p>");
        }

        if (score.MissingSkills.Count > 0)
        {
            builder.Append("<p class=\"job__skills job__skills--miss\"><span>Falta:</span> ");
            builder.Append(E(string.Join(", ", score.MissingSkills.Take(6))));
            if (score.MissingSkills.Count > 6) builder.Append($" +{score.MissingSkills.Count - 6}");
            builder.Append("</p>");
        }

        builder.Append("<div class=\"job__foot\">");
        builder.Append($"<span class=\"job__src\">Fuente: {E(job.Source)}</span>");
        builder.Append(DirectBadge(job));
        builder.Append(SafeLink(job.Url, job.HasDirectEmployerLink ? "Postularse ↗" : "Ver aviso ↗"));
        builder.Append("</div>");
        builder.Append("</li>");
    }

    /// <summary>
    /// Distingue una oferta que abre directo en el empleador de una que vive en un agregador.
    /// Varias bolsas (RemoteOK, Jobicy) muestran su propia página, y algunas la esconden detrás de
    /// una suscripción; avisarlo evita que parezca que el link está roto.
    /// </summary>
    private static string DirectBadge(JobPosting job) => job.HasDirectEmployerLink
        ? "<span class=\"badge badge--direct\" title=\"Se abre en el sitio del empleador, sin registro\">Acceso directo</span>"
        : "<span class=\"badge badge--board\" title=\"Se abre en el agregador; puede pedir cuenta para ver la oferta\">Vía agregador</span>";

    private static void AppendFact(StringBuilder builder, string label, string value) =>
        builder.Append($"<li><span>{E(label)}</span>{E(value)}</li>");

    // ---------------------------------------------------------------- helpers

    private static string VerdictKey(FitVerdict verdict) => verdict switch
    {
        FitVerdict.StrongFit => "strong",
        FitVerdict.GoodFit => "good",
        FitVerdict.Stretch => "stretch",
        _ => "skip"
    };

    private static string VerdictText(FitVerdict verdict) => verdict switch
    {
        FitVerdict.StrongFit => "Encaje fuerte",
        FitVerdict.GoodFit => "Buen encaje",
        FitVerdict.Stretch => "Alcanzable",
        _ => "Descartar"
    };

    private static string SeniorityText(SeniorityLevel level) => level switch
    {
        SeniorityLevel.Intern => "Pasante",
        SeniorityLevel.Junior => "Junior",
        SeniorityLevel.Mid => "Mid",
        SeniorityLevel.Senior => "Senior",
        SeniorityLevel.Staff => "Staff",
        SeniorityLevel.Lead => "Lead",
        _ => "Sin especificar"
    };

    private static string SalaryText(JobPosting job)
    {
        if (job.SalaryMin is null && job.SalaryMax is null) return "—";

        var currency = string.IsNullOrWhiteSpace(job.SalaryCurrency) ? "" : job.SalaryCurrency + " ";
        var period = string.IsNullOrWhiteSpace(job.SalaryPeriod) ? "" : $" / {job.SalaryPeriod}";

        var range = job.SalaryMin is null
            ? $"≤ {job.SalaryMax!.Value.ToString("N0", Culture)}"
            : job.SalaryMax is null
                ? $"{job.SalaryMin.Value.ToString("N0", Culture)}+"
                : $"{job.SalaryMin.Value.ToString("N0", Culture)}–{job.SalaryMax.Value.ToString("N0", Culture)}";

        return $"{currency}{range}{period}".Trim();
    }

    /// <summary>Fecha de publicación, o "—" si la fuente no la expone (nunca se asume "hoy").</summary>
    private static string PublishedText(JobPosting job, DateTimeOffset now)
    {
        if (job.PublishedAt == default) return "—";

        var days = (now - job.PublishedAt).TotalDays;
        if (days < 0) return job.PublishedAt.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (days < 1) return "hoy";
        if (days < 2) return "ayer";
        if (days < 30) return $"hace {(int)days} días";
        return job.PublishedAt.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static string GeneratedText(SearchReport report) =>
        report.GeneratedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static bool IsSoftGroup(string title) =>
        title.Contains("blanda", StringComparison.OrdinalIgnoreCase)
        || title.Contains("soft", StringComparison.OrdinalIgnoreCase);

    /// <summary>Escapado HTML estricto: el contenido viene de fuentes de terceros.</summary>
    public static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>Sólo emite un enlace si la URL es http(s) absoluta; si no, lo muestra como texto.</summary>
    public static string SafeLink(string? url, string label)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;

        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            return $"<a class=\"job__link\" href=\"{E(parsed.AbsoluteUri)}\" rel=\"noopener noreferrer nofollow\" target=\"_blank\">{E(label)}</a>";
        }

        return $"<span class=\"job__link job__link--off\">{E(label)}</span>";
    }

    private const string FaviconSvg =
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'><rect width='64' height='64' rx='14' fill='%23111827'/><circle cx='32' cy='32' r='6' fill='%2334d399'/><circle cx='32' cy='32' r='16' fill='none' stroke='%2334d399' stroke-width='3' opacity='.65'/><circle cx='32' cy='32' r='25' fill='none' stroke='%2334d399' stroke-width='2' opacity='.3'/></svg>";

    private const string Styles = """
        :root{
          --bg:#0b1020;--bg-2:#0f172a;--card:#141c30;--card-2:#182240;
          --ink:#e8ecf6;--muted:#94a3b8;--line:#243049;
          --accent:#34d399;--brand:#60a5fa;
          --strong:#34d399;--good:#60a5fa;--stretch:#fbbf24;--skip:#94a3b8;
          --shadow:0 10px 30px rgba(2,6,23,.45);
          --radius:16px;
        }
        @media (prefers-color-scheme: light){
          :root{
            --bg:#f4f6fb;--bg-2:#eef2fa;--card:#ffffff;--card-2:#f7f9ff;
            --ink:#0f172a;--muted:#5b6478;--line:#dfe5f1;
            --accent:#059669;--brand:#1d4ed8;
            --strong:#059669;--good:#1d4ed8;--stretch:#b45309;--skip:#64748b;
            --shadow:0 10px 24px rgba(15,23,42,.08);
          }
        }
        *{box-sizing:border-box}
        html{scroll-behavior:smooth}
        body{
          margin:0;background:radial-gradient(1200px 600px at 50% -10%,var(--bg-2),var(--bg) 60%);
          color:var(--ink);line-height:1.55;
          font-family:ui-sans-serif,system-ui,-apple-system,"Segoe UI",Roboto,Helvetica,Arial,sans-serif;
          -webkit-font-smoothing:antialiased;
        }
        .wrap{width:100%;max-width:72rem;margin:0 auto;padding:0 clamp(1rem,3vw,2rem)}
        .skip{position:absolute;left:-9999px;top:0;background:var(--accent);color:#04120c;padding:.6rem 1rem;border-radius:0 0 .6rem 0;z-index:10}
        .skip:focus{left:0}
        a{color:var(--brand)}
        :focus-visible{outline:2px solid var(--accent);outline-offset:3px;border-radius:6px}
        .hidden{display:none}

        .hero{padding:clamp(2rem,6vw,4.5rem) 0 clamp(1.5rem,4vw,3rem);position:relative;overflow:hidden}
        .hero::after{
          content:"";position:absolute;inset:auto 0 0 0;height:1px;
          background:linear-gradient(90deg,transparent,var(--line),transparent);
        }
        .hero__top{display:flex;justify-content:space-between;align-items:baseline;gap:1rem;flex-wrap:wrap}
        .hero__brand{margin:0;font-weight:800;letter-spacing:-.02em;font-size:1.1rem}
        .dot{color:var(--accent)}
        .hero__stamp{margin:0;color:var(--muted);font-size:.82rem;font-variant-numeric:tabular-nums}
        .hero__title{
          margin:1.2rem 0 .6rem;font-size:clamp(2rem,6vw,3.6rem);line-height:1.05;
          letter-spacing:-.03em;font-weight:800;max-width:22ch;
        }
        .hero__accent{
          background:linear-gradient(100deg,var(--accent),var(--brand));
          -webkit-background-clip:text;background-clip:text;color:transparent;
        }
        .hero__lede{margin:0;color:var(--muted);font-size:clamp(1rem,2.2vw,1.15rem);max-width:60ch}
        .hero__stats{
          margin-top:clamp(1.5rem,4vw,2.4rem);
          display:grid;grid-template-columns:repeat(auto-fit,minmax(8.5rem,1fr));gap:.7rem;
        }
        .stat{
          background:color-mix(in srgb,var(--card) 88%,transparent);
          border:1px solid var(--line);border-radius:var(--radius);
          padding:.9rem 1rem;box-shadow:var(--shadow);
        }
        .stat b{display:block;font-size:clamp(1.5rem,3.5vw,2rem);line-height:1.1;font-variant-numeric:tabular-nums}
        .stat span{color:var(--muted);font-size:.72rem;text-transform:uppercase;letter-spacing:.09em}

        .profile,.sources,.results{
          margin-top:clamp(1.6rem,4vw,2.4rem);background:var(--card);border:1px solid var(--line);
          border-radius:var(--radius);padding:clamp(1rem,2.5vw,1.5rem);box-shadow:var(--shadow);
        }
        .profile__label{margin:0 0 .8rem;font-size:.72rem;text-transform:uppercase;letter-spacing:.1em;color:var(--muted)}
        .profile__meta{list-style:none;margin:0;padding:0;display:flex;flex-wrap:wrap;gap:.4rem 1.4rem;font-size:.9rem}
        .profile__k{color:var(--muted);margin-right:.35rem}
        .skills{list-style:none;margin:1rem 0 0;padding:0;display:flex;flex-wrap:wrap;gap:.4rem}
        .skills li{
          font-size:.78rem;padding:.28rem .6rem;border-radius:999px;
          border:1px solid var(--line);background:var(--card-2);color:var(--ink);
        }

        .sources ul{list-style:none;margin:0;padding:0;display:flex;flex-wrap:wrap;gap:.5rem}
        .source{
          display:inline-flex;align-items:center;gap:.5rem;font-size:.8rem;
          border:1px solid var(--line);border-radius:999px;padding:.3rem .75rem;background:var(--card-2);
        }
        .source__name{font-weight:600}
        .source__val{color:var(--muted);font-variant-numeric:tabular-nums}
        .source--error{border-color:color-mix(in srgb,var(--stretch) 55%,var(--line))}

        .results__head{display:flex;justify-content:space-between;align-items:center;gap:1rem;flex-wrap:wrap;margin-bottom:1rem}
        .results__head h2{margin:0;font-size:1.05rem;text-transform:uppercase;letter-spacing:.08em;color:var(--muted)}
        .chips{display:flex;flex-wrap:wrap;gap:.45rem}
        .chip{
          font:inherit;font-size:.8rem;cursor:pointer;color:var(--muted);
          background:var(--card-2);border:1px solid var(--line);border-radius:999px;padding:.34rem .8rem;
          transition:background .15s ease,color .15s ease,border-color .15s ease;
        }
        .chip:hover{color:var(--ink);border-color:color-mix(in srgb,var(--accent) 40%,var(--line))}
        .chip.is-active{background:var(--accent);border-color:var(--accent);color:#04120c;font-weight:600}
        .chip__n{opacity:.75;font-variant-numeric:tabular-nums}

        .jobs{list-style:none;margin:0;padding:0;display:grid;gap:.9rem}
        .job{
          border:1px solid var(--line);border-radius:var(--radius);padding:1rem 1.1rem;
          background:linear-gradient(180deg,var(--card-2),var(--card));
          transition:transform .18s ease,border-color .18s ease,box-shadow .18s ease;
        }
        .job:hover{transform:translateY(-2px);border-color:color-mix(in srgb,var(--accent) 35%,var(--line));box-shadow:var(--shadow)}
        .job__head{display:flex;align-items:flex-start;gap:.9rem}
        .job__score{
          flex:0 0 auto;display:flex;align-items:baseline;gap:.1rem;
          font-variant-numeric:tabular-nums;color:var(--ink);
        }
        .job__score b{font-size:1.7rem;line-height:1}
        .job__score span{font-size:.8rem;color:var(--muted)}
        .job__titles{flex:1 1 auto;min-width:0}
        .job__title{margin:0;font-size:1.02rem;line-height:1.3;overflow-wrap:anywhere}
        .job__company{margin:.15rem 0 0;color:var(--muted);font-size:.86rem}
        .tag{
          flex:0 0 auto;font-size:.72rem;font-weight:700;letter-spacing:.03em;
          padding:.25rem .6rem;border-radius:999px;color:#04120c;background:var(--skip);white-space:nowrap;
        }
        .tag--strong{background:var(--strong)}
        .tag--good{background:var(--good)}
        .tag--stretch{background:var(--stretch)}
        .tag--skip{background:var(--skip)}
        .job__facts{list-style:none;margin:.85rem 0 0;padding:0;display:flex;flex-wrap:wrap;gap:.35rem 1.2rem;font-size:.82rem}
        .job__facts li{display:inline-flex;gap:.35rem}
        .job__facts li span{color:var(--muted)}
        .job__skills{margin:.7rem 0 0;font-size:.82rem;color:var(--ink);overflow-wrap:anywhere}
        .job__skills span{color:var(--muted)}
        .job__skills--miss{color:var(--muted)}
        .job__foot{display:flex;justify-content:space-between;align-items:center;gap:1rem;margin-top:.9rem;flex-wrap:wrap}
        .job__src{color:var(--muted);font-size:.76rem}
        .badge{font-size:.7rem;font-weight:600;letter-spacing:.02em;padding:.2rem .55rem;border-radius:999px;white-space:nowrap}
        .badge--direct{background:color-mix(in srgb,var(--accent) 16%,transparent);color:var(--accent);border:1px solid color-mix(in srgb,var(--accent) 40%,var(--line))}
        .badge--board{background:transparent;color:var(--muted);border:1px solid var(--line)}
        .job__foot{gap:.5rem}
        .job__link{
          font-size:.86rem;font-weight:600;text-decoration:none;padding:.35rem .8rem;
          border-radius:999px;border:1px solid color-mix(in srgb,var(--accent) 45%,var(--line));
          color:var(--accent);
        }
        .job__link:hover{background:color-mix(in srgb,var(--accent) 14%,transparent)}
        .job__link--off{color:var(--muted);border-color:var(--line)}

        .empty{border:1px dashed var(--line);border-radius:var(--radius);padding:1.6rem;text-align:center}
        .empty__title{margin:0 0 .4rem;font-weight:700}
        .empty__body{margin:0;color:var(--muted);font-size:.9rem}

        .foot{margin-top:clamp(2rem,5vw,3.5rem);padding:1.6rem 0 2.6rem;border-top:1px solid var(--line);color:var(--muted)}
        .foot p{margin:.3rem 0;font-size:.8rem}
        .foot__meta{font-variant-numeric:tabular-nums}

        @media (max-width:30rem){
          .job__head{flex-wrap:wrap}
          .job__score b{font-size:1.4rem}
          .hero__stats{grid-template-columns:repeat(2,1fr)}
          .results__head{align-items:flex-start}
        }
        @media (min-width:120rem){
          .wrap{max-width:88rem}
          .jobs{grid-template-columns:1fr 1fr}
        }
        @media (orientation:landscape) and (max-height:32rem){
          .hero{padding-top:1.6rem;padding-bottom:1.4rem}
          .hero__title{font-size:clamp(1.6rem,3.2vw,2.4rem)}
        }
        @media (prefers-reduced-motion:reduce){
          html{scroll-behavior:auto}
          *{transition:none !important;animation:none !important}
          .job:hover{transform:none}
        }
        @media (prefers-contrast:more){
          :root{--line:#9aa7bd;--muted:#cbd5e1}
          .job,.profile,.sources,.results,.stat{border-width:2px}
          .job__link{border-width:2px}
        }
        """;

    private const string Script = """
        (() => {
          const chips = Array.from(document.querySelectorAll('.chip'));
          const jobs = Array.from(document.querySelectorAll('.job'));
          const empty = document.getElementById('filtered-empty');

          const apply = (filter) => {
            let visible = 0;
            for (const job of jobs) {
              const match =
                filter === 'all' ||
                (filter === 'direct' ? job.dataset.direct === '1' : job.dataset.verdict === filter);
              job.classList.toggle('hidden', !match);
              if (match) visible += 1;
            }
            if (empty) empty.classList.toggle('hidden', visible > 0 || jobs.length === 0);
            for (const chip of chips) {
              const active = chip.dataset.filter === filter;
              chip.classList.toggle('is-active', active);
              chip.setAttribute('aria-pressed', active ? 'true' : 'false');
            }
          };

          for (const chip of chips) {
            chip.addEventListener('click', () => apply(chip.dataset.filter || 'all'));
          }
        })();
        """;
}
