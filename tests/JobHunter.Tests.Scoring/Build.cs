using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>Fábrica de entidades para los tests: datos sintéticos, ninguno inventado de fuentes reales.</summary>
internal static class Build
{
    public static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    public static JobPosting Job(
        string title = "Full Stack Developer",
        string company = "Acme",
        string description = "",
        IEnumerable<string>? tags = null,
        IEnumerable<string>? regions = null,
        bool isRemote = true,
        RemoteScope scope = RemoteScope.Worldwide,
        SeniorityLevel seniority = SeniorityLevel.Mid,
        DateTimeOffset? publishedAt = null,
        decimal? salaryMin = null,
        decimal? salaryMax = null,
        string? currency = null,
        string? period = null,
        string url = "https://example.test/job/1",
        string source = "test-source",
        string id = "job-1") =>
        new()
        {
            Id = id,
            Source = source,
            ExternalId = id,
            Title = title,
            Company = company,
            Url = url,
            DescriptionText = description,
            Tags = tags?.ToList() ?? [],
            Regions = regions?.ToList() ?? [],
            IsRemote = isRemote,
            RemoteScope = scope,
            Seniority = seniority,
            PublishedAt = publishedAt ?? Now.AddDays(-1),
            FetchedAt = Now,
            SalaryMin = salaryMin,
            SalaryMax = salaryMax,
            SalaryCurrency = currency,
            SalaryPeriod = period
        };

    /// <summary>Aviso sin fecha de publicación: <c>PublishedAt</c> queda en <c>default</c>.</summary>
    public static JobPosting JobWithoutDate(
        string title = "Sin rol",
        string description = "Sin skills",
        IEnumerable<string>? regions = null,
        bool isRemote = true,
        RemoteScope scope = RemoteScope.Worldwide) =>
        new()
        {
            Id = "job-sin-fecha",
            Source = "test-source",
            ExternalId = "job-sin-fecha",
            Title = title,
            Company = "Acme",
            Url = "https://example.test/job/sin-fecha",
            DescriptionText = description,
            Tags = [],
            Regions = regions?.ToList() ?? [],
            IsRemote = isRemote,
            RemoteScope = scope,
            Seniority = SeniorityLevel.Mid,
            PublishedAt = default,
            FetchedAt = Now
        };

    public static CandidateProfile Profile(params (string Title, string[] Items)[] groups) =>
        new()
        {
            Name = "Roque J. Rivas",
            Headline = "Desarrollador Full Stack · Docente",
            Location = "Buenos Aires, Argentina · Remoto",
            UtcOffsetMinutes = -180,
            YearsExperience = 6,
            SkillGroups = groups.Length == 0
                ? DefaultSkillGroups
                : groups.Select(g => new SkillGroup(g.Title, g.Items)).ToList(),
            Projects =
            [
                new ProjectEvidence("RepoLens", "Auditoría de repositorios", [".NET 10", "React 19"], ["38 tests"])
            ],
            PreferredTitles = ["Full Stack Developer", "Desarrollador Full Stack", ".NET Developer", "React Developer"],
            Availability = [new AvailabilityWindow("Modalidad", "100% remoto")],
            Languages = ["Español", "Inglés"]
        };

    public static IReadOnlyList<SkillGroup> DefaultSkillGroups { get; } =
    [
        new SkillGroup("Backend", ["C#", ".NET 9 / 10", "ASP.NET Core", "Minimal APIs", "EF Core", "JWT", "GraphQL", "REST"]),
        new SkillGroup("Frontend", ["React 19", "Next.js 16", "TypeScript", "Tailwind CSS", "Blazor"]),
        new SkillGroup("Arquitectura y pruebas", ["Clean Architecture", "DDD", "SOLID", "xUnit", "Moq"]),
        new SkillGroup("Datos", ["PostgreSQL", "MySQL", "SQLite"]),
        new SkillGroup("Infraestructura y herramientas", ["Docker", "GitHub Actions", "Serilog", "FluentValidation", "Redis"])
    ];

    /// <summary>Scorer con reloj fijo: la frescura queda determinística.</summary>
    public static MatchScorer Scorer() => new(() => Now);

    /// <summary>
    /// Raíz del repositorio ubicada a partir del archivo fuente de este test
    /// (<c>[CallerFilePath]</c>), que siempre está dentro del árbol. Independiente del cwd.
    /// </summary>
    public static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = Path.GetDirectoryName(sourceFile);
        var root = RepoPaths.FindRoot(directory ?? Directory.GetCurrentDirectory())
                   ?? RepoPaths.FindRoot(AppContext.BaseDirectory)
                   ?? throw new InvalidOperationException(
                       $"No se encontró {RepoPaths.SolutionFileName} subiendo desde {sourceFile}.");

        return root;
    }
}
