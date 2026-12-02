using System.Text;
using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Reportes: formato estable para un <see cref="SearchReport"/> sintético, español, campos que no
/// existen como "—" y escapado de HTML (un título con &lt;script&gt; no debe inyectarse).
/// </summary>
public sealed class ReportWritersTests
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- Markdown

    [Fact]
    public async Task Markdown_HasStableStructure()
    {
        var markdown = await WriteMarkdownAsync(SampleReport());

        Assert.StartsWith("# JobHunter — Reporte de búsqueda remota", markdown);
        Assert.Contains("## Resumen", markdown);
        Assert.Contains("## Fuentes", markdown);
        Assert.Contains("## Avisos", markdown);
        Assert.Contains("| Avisos evaluados | 2 |", markdown);
        Assert.Contains("| Elegibles (remoto + región) | 1 |", markdown);
        Assert.Contains("| Encaje fuerte (≥80) | 1 |", markdown);
        Assert.Contains("| Descartados | 1 |", markdown);
        Assert.Contains("| remotive | 5 | OK |", markdown);
        Assert.Contains("| broken | 0 | Error: timeout simulado |", markdown);
        Assert.Contains("### 1. Full Stack Developer (.NET + React) — Acme", markdown);
        Assert.Contains("**Puntaje:** 100/100 · Encaje fuerte", markdown);
        Assert.Contains("**Salario:** USD 3.000–4.500 / month", markdown);
        Assert.Contains("**Publicado:** 2026-03-14", markdown);
    }

    [Fact]
    public async Task Markdown_IsStableBetweenRuns()
    {
        var first = await WriteMarkdownAsync(SampleReport());
        var second = await WriteMarkdownAsync(SampleReport());

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Markdown_UsesDashesForMissingSalaryAndDate()
    {
        var markdown = await WriteMarkdownAsync(SampleReport());

        // El segundo aviso no tiene salario ni fecha: nunca se inventan.
        Assert.Contains("**Salario:** —", markdown);
        Assert.Contains("**Publicado:** —", markdown);
        Assert.DoesNotContain("0–0", markdown);
    }

    [Fact]
    public async Task Markdown_EscapesPipesAndAngleBrackets()
    {
        var markdown = await WriteMarkdownAsync(SampleReport());

        Assert.Contains("&lt;script&gt;", markdown);
        Assert.DoesNotContain("<script>", markdown);
        Assert.Contains("\\|", markdown);
    }

    [Fact]
    public async Task Markdown_EmptyReport_StillRenders()
    {
        var report = new SearchReport
        {
            GeneratedAt = GeneratedAt,
            Profile = Build.Profile(),
            Sources = [],
            Jobs = []
        };

        var markdown = await WriteMarkdownAsync(report);

        Assert.Contains("Sin avisos para mostrar", markdown);
        Assert.Contains("Sin fuentes consultadas", markdown);
    }

    [Fact]
    public void Markdown_ExtensionIsMd() => Assert.Equal(".md", new MarkdownReportWriter().Extension);

    // ---------------------------------------------------------------- HTML

    [Fact]
    public async Task Html_EscapesThirdPartyData_NeverInjectsScripts()
    {
        var html = await WriteHtmlAsync(SampleReport());

        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("</script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task Html_IsSelfContainedWithInlineCssAndBadges()
    {
        var html = await WriteHtmlAsync(SampleReport());

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<style>", html);
        Assert.Contains("name=\"viewport\"", html);
        Assert.Contains("class=\"badge strong\"", html);
        Assert.Contains("class=\"badge skip\"", html);
        Assert.Contains("Encaje fuerte", html);
        Assert.Contains("Descartar", html);
        Assert.Contains("Full Stack Developer (.NET + React)", html);
        // Sin recursos externos: nada de <link rel="stylesheet"> ni <script src>.
        Assert.DoesNotContain("<link", html);
    }

    [Fact]
    public async Task Html_OnlyEmitsLinksForHttpUrls()
    {
        var html = await WriteHtmlAsync(SampleReport());

        Assert.Contains("href=\"https://example.test/jobs/1\"", html);
        Assert.Contains("rel=\"noopener noreferrer nofollow\"", html);
        // Un href javascript: nunca se convierte en enlace.
        Assert.DoesNotContain("href=\"javascript:", html);
    }

    [Fact]
    public async Task Html_ShowsSourcesAndSummary()
    {
        var html = await WriteHtmlAsync(SampleReport());

        Assert.Contains("remotive", html);
        Assert.Contains("timeout simulado", html);
        Assert.Contains("<b>2</b>", html);
        Assert.Contains("Avisos evaluados", html);
    }

    [Fact]
    public void Html_ExtensionIsHtml() => Assert.Equal(".html", new HtmlReportWriter().Extension);

    [Fact]
    public void Html_EncodeHandlesNull()
    {
        Assert.Equal(string.Empty, HtmlReportWriter.E(""));
        Assert.Equal("a &amp; b", HtmlReportWriter.E("a & b"));
        Assert.Equal("—", HtmlReportWriter.SafeLink(null));
    }

    // ---------------------------------------------------------------- JSON

    [Fact]
    public async Task Json_SerializesFullReportInCamelCase()
    {
        var json = await WriteJsonAsync(SampleReport());

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.True(root.TryGetProperty("generatedAt", out _));
        Assert.True(root.TryGetProperty("profile", out var profile));
        Assert.True(profile.TryGetProperty("yearsExperience", out _));
        Assert.True(profile.TryGetProperty("skillGroups", out _));
        Assert.True(root.TryGetProperty("sources", out var sources));
        Assert.Equal(2, sources.GetArrayLength());
        Assert.True(root.TryGetProperty("jobs", out var jobs));
        Assert.Equal(2, jobs.GetArrayLength());

        var first = jobs[0];
        Assert.True(first.TryGetProperty("job", out var job));
        Assert.True(first.TryGetProperty("score", out var score));
        Assert.Equal("Full Stack Developer (.NET + React)", job.GetProperty("title").GetString());
        Assert.Equal(100, score.GetProperty("total").GetInt32());

        // Enums como string (no como número).
        Assert.Equal(JsonValueKind.String, score.GetProperty("verdict").ValueKind);
        Assert.Equal("strongFit", score.GetProperty("verdict").GetString());
        Assert.Equal("worldwide", job.GetProperty("remoteScope").GetString());
    }

    [Fact]
    public void Json_ExtensionIsJson() => Assert.Equal(".json", new JsonReportWriter().Extension);

    [Fact]
    public async Task Writers_TruncateTheTargetStreamSoRewritingIsClean()
    {
        using var stream = new MemoryStream();
        var writer = new MarkdownReportWriter();

        await using (var first = new MemoryStream())
        {
            await writer.WriteAsync(SampleReport(), first);
            var bytes = first.ToArray();
            await stream.WriteAsync(bytes);
        }

        await writer.WriteAsync(SampleReport(), stream);
        var text = Encoding.UTF8.GetString(stream.ToArray());

        // Un solo encabezado: la segunda escritura no se concatenó.
        Assert.Equal(1, CountOccurrences(text, "# JobHunter — Reporte de búsqueda remota"));
    }

    [Fact]
    public async Task AllWriters_ProduceDistinctExtensions()
    {
        IReportWriter[] writers = [new MarkdownReportWriter(), new HtmlReportWriter(), new JsonReportWriter()];

        Assert.Equal([".md", ".html", ".json"], writers.Select(w => w.Extension));
        Assert.Equal(3, writers.Select(w => w.Extension).Distinct().Count());
    }

    // ---------------------------------------------------------------- datos sintéticos

    private static async Task<string> WriteMarkdownAsync(SearchReport report) =>
        await WriteAsync(new MarkdownReportWriter(), report);

    private static async Task<string> WriteHtmlAsync(SearchReport report) =>
        await WriteAsync(new HtmlReportWriter(), report);

    private static async Task<string> WriteJsonAsync(SearchReport report) =>
        await WriteAsync(new JsonReportWriter(), report);

    private static async Task<string> WriteAsync(IReportWriter writer, SearchReport report)
    {
        using var stream = new MemoryStream();
        await writer.WriteAsync(report, stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static SearchReport SampleReport()
    {
        var strongJob = new JobPosting
        {
            Id = "remotive-1",
            Source = "remotive",
            ExternalId = "1",
            Title = "Full Stack Developer (.NET + React)",
            Company = "Acme",
            Url = "https://example.test/jobs/1",
            DescriptionText = "C# .NET ASP.NET Core Minimal APIs EF Core JWT GraphQL REST React Next.js TypeScript " +
                              "Tailwind CSS Blazor Clean Architecture DDD SOLID xUnit Moq PostgreSQL MySQL SQLite " +
                              "Docker GitHub Actions Serilog FluentValidation Redis",
            LocationRestriction = "Worldwide",
            Regions = ["Worldwide", "LATAM"],
            IsRemote = true,
            RemoteScope = RemoteScope.Worldwide,
            Seniority = SeniorityLevel.Junior,
            Tags = ["dotnet", "react"],
            SalaryMin = 3000m,
            SalaryMax = 4500m,
            SalaryCurrency = "USD",
            SalaryPeriod = "month",
            EmploymentType = "full-time",
            PublishedAt = new DateTimeOffset(2026, 3, 14, 9, 0, 0, TimeSpan.Zero),
            FetchedAt = GeneratedAt
        };

        var skippedJob = new JobPosting
        {
            Id = "broken-1",
            Source = "broken",
            ExternalId = "1",
            Title = "Analista de marketing <script>alert('xss')</script> | remoto",
            Company = "Terceros & Cía <b>",
            // Un esquema no http nunca debe terminar en un href.
            Url = "javascript:alert(1)",
            DescriptionText = "Sin relación con el perfil",
            Regions = ["Europe"],
            IsRemote = false,
            RemoteScope = RemoteScope.Unknown,
            Seniority = SeniorityLevel.Senior,
            Tags = [],
            PublishedAt = default,
            FetchedAt = GeneratedAt
        };

        var scorer = Build.Scorer();
        var profile = Build.Profile();

        return new SearchReport
        {
            GeneratedAt = GeneratedAt,
            Profile = profile,
            Sources =
            [
                new SourceRun("remotive", 5, true, null),
                new SourceRun("broken", 0, false, "timeout simulado")
            ],
            Jobs =
            [
                new ScoredJob(strongJob, scorer.Score(strongJob, profile)),
                new ScoredJob(skippedJob, scorer.Score(skippedJob, profile))
            ]
        };
    }
}
