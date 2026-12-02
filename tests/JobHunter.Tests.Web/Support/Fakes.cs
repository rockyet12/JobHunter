using System.Collections.Concurrent;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Tests.Web.Support;

/// <summary>
/// Fakes del proyecto Web. No dependen de las implementaciones de infraestructura:
/// el host de test reemplaza TODOS los contratos por estas clases.
/// </summary>
public static class Fakes
{
    public static CandidateProfile Profile() => new()
    {
        Name = "Roque J. Rivas",
        Headline = "Full Stack .NET + React",
        Location = "Buenos Aires, Argentina",
        TimeZoneId = "America/Argentina/Buenos_Aires",
        UtcOffsetMinutes = -180,
        YearsExperience = 6,
        SkillGroups =
        [
            new SkillGroup("Backend", ["C#", ".NET", "ASP.NET Core", "SQL Server"]),
            new SkillGroup("Frontend", ["React", "TypeScript", "CSS"])
        ],
        Projects =
        [
            new ProjectEvidence("JobHunter", "Radar de empleos remotos", ["C#", "React"], ["Scoring 0–100"])
        ],
        PreferredTitles = ["Full Stack Developer", "Backend .NET"],
        Availability = [new AvailabilityWindow("Lunes a viernes", "14:00–22:00 (GMT-3)")],
        Languages = ["Español", "Inglés"]
    };

    /// <summary>Snapshot de GitHub con repos variados (fork, sin descripción, muchas estrellas).</summary>
    public static GitHubSnapshot GitHub() => new(
        Login: "roquerivas",
        Url: "https://github.com/roquerivas",
        Repositories:
        [
            new RepositoryEvidence(
                "jobhunter",
                "https://github.com/roquerivas/jobhunter",
                "Radar de empleos remotos con scoring 0–100.",
                ["C#", "TypeScript"],
                128,
                IsFork: false,
                PushedAt: new DateTimeOffset(2025, 5, 2, 10, 0, 0, TimeSpan.Zero)),
            new RepositoryEvidence(
                "repo-auditor",
                "https://github.com/roquerivas/repo-auditor",
                null,
                ["C#"],
                42,
                IsFork: false,
                PushedAt: new DateTimeOffset(2025, 4, 18, 9, 30, 0, TimeSpan.Zero)),
            new RepositoryEvidence(
                "dotnet-kit",
                "https://github.com/roquerivas/dotnet-kit",
                "Plantilla de Minimal API con tests.",
                ["C#", "Shell"],
                17,
                IsFork: false,
                PushedAt: new DateTimeOffset(2025, 3, 5, 12, 0, 0, TimeSpan.Zero)),
            // Un fork: nunca debería encabezar la lista de relevantes.
            new RepositoryEvidence(
                "fork-awesome",
                "https://github.com/roquerivas/fork-awesome",
                "Fork de una lista de recursos.",
                ["JavaScript"],
                900,
                IsFork: true,
                PushedAt: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero))
        ],
        Languages: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["C#"] = 70,
            ["TypeScript"] = 20,
            ["Shell"] = 10
        },
        FetchedAt: new DateTimeOffset(2025, 5, 3, 8, 0, 0, TimeSpan.Zero));

    /// <summary>Snapshot de LinkedIn con headline y skills declaradas.</summary>
    public static LinkedInSnapshot LinkedIn() => new(
        Url: "https://www.linkedin.com/in/roquerivas",
        Headline: "Full Stack .NET + React · remoto",
        Skills: ["C#", ".NET", "React", "TypeScript", "SQL Server", "Azure"],
        Positions: ["Full Stack Developer en Acme"],
        UpdatedAt: new DateTimeOffset(2025, 4, 20, 15, 30, 0, TimeSpan.Zero));

    /// <summary>Perfil con GitHub y LinkedIn adjuntos (para /api/profile y /api/health).</summary>
    public static CandidateProfile ProfileWithEvidence() => Copy(
        Profile(),
        github: GitHub(),
        linkedin: LinkedIn());

    /// <summary>Perfil con GitHub pero sin LinkedIn: ejercita los flags por separado.</summary>
    public static CandidateProfile ProfileWithGitHubOnly() => Copy(Profile(), github: GitHub(), linkedin: null);

    /// <summary>Copia el perfil cambiando sólo la evidencia externa.</summary>
    public static CandidateProfile Copy(
        CandidateProfile source,
        GitHubSnapshot? github = null,
        LinkedInSnapshot? linkedin = null) => new()
    {
        Name = source.Name,
        Headline = source.Headline,
        Location = source.Location,
        TimeZoneId = source.TimeZoneId,
        UtcOffsetMinutes = source.UtcOffsetMinutes,
        YearsExperience = source.YearsExperience,
        SkillGroups = source.SkillGroups,
        Projects = source.Projects,
        PreferredTitles = source.PreferredTitles,
        Availability = source.Availability,
        Languages = source.Languages,
        GitHub = github,
        LinkedIn = linkedin
    };

    public static JobPosting Job(string id, bool remote = true, decimal? salaryMin = null, decimal? salaryMax = null) => new()
    {
        Id = id,
        Source = "FakeSource",
        ExternalId = id,
        Title = $"Senior .NET Developer {id}",
        Company = "Acme Remote",
        Url = $"https://example.test/jobs/{id}",
        DescriptionText = "Remote worldwide role with .NET and React.",
        Regions = ["Worldwide"],
        IsRemote = remote,
        RemoteScope = remote ? RemoteScope.Worldwide : RemoteScope.CountrySpecific,
        Seniority = SeniorityLevel.Senior,
        Tags = ["dotnet", "react"],
        SalaryMin = salaryMin,
        SalaryMax = salaryMax,
        SalaryCurrency = salaryMin is null ? null : "USD",
        SalaryPeriod = salaryMin is null ? null : "year",
        PublishedAt = new DateTimeOffset(2025, 5, 1, 12, 0, 0, TimeSpan.Zero),
        FetchedAt = new DateTimeOffset(2025, 5, 2, 12, 0, 0, TimeSpan.Zero)
    };

    public static MatchScore Strong() => new(
        Total: 88, SkillPoints: 36, TitlePoints: 18, RemotePoints: 15, SeniorityPoints: 9, FreshnessPoints: 10,
        MatchedSkills: ["C#", ".NET", "React"], MissingSkills: [], Verdict: FitVerdict.StrongFit, IsEligible: true);
}

/// <summary>Fuente de empleos configurable, con nombre propio para /api/health.</summary>
public sealed class FakeJobSource(string name, Func<IReadOnlyList<JobPosting>> jobs) : IJobSource
{
    public string Name => name;

    public Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default) =>
        Task.FromResult(jobs());
}

/// <summary>Fuente que siempre falla: ejercita el reporte de fuentes caídas.</summary>
public sealed class FailingJobSource(string name = "BrokenSource") : IJobSource
{
    public string Name => name;

    public Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default) =>
        throw new HttpRequestException("timeout simulado");
}

/// <summary>Proveedor de perfil en memoria; null simula "no hay perfil" (404/409).</summary>
public sealed class FakeProfileProvider(CandidateProfile? profile) : IProfileProvider
{
    public string Describe() => profile is null ? "sin perfil" : profile.Name;

    public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) => Task.FromResult(profile);
}

/// <summary>Proveedor que siempre falla: /api/health debe sobrevivir y no filtrar la ruta.</summary>
public sealed class BrokenProfileProvider(string? message = null) : IProfileProvider
{
    public string Describe() => "/ruta/interna/secreta/profile.json";

    public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException(
            message ?? "no se pudo leer /ruta/interna/secreta/profile.json");
}

/// <summary>Scorer determinista: siempre el mismo score fuerte.</summary>
public sealed class FakeMatchScorer : IMatchScorer
{
    public MatchScore Score(JobPosting job, CandidateProfile profile) => Fakes.Strong();
}

/// <summary>Almacén en memoria que registra lo que recibe.</summary>
public sealed class FakeJobStore : IJobStore
{
    private readonly ConcurrentDictionary<string, JobPosting> _jobs = new(StringComparer.OrdinalIgnoreCase);

    public bool Initialized { get; private set; }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        Initialized = true;
        return Task.CompletedTask;
    }

    public Task<int> UpsertAsync(IEnumerable<JobPosting> jobs, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var job in jobs)
            if (_jobs.TryAdd(job.Id, job)) count++;

        return Task.FromResult(count);
    }

    public Task<IReadOnlyList<JobPosting>> GetRecentAsync(int limit = 500, CancellationToken ct = default)
    {
        IReadOnlyList<JobPosting> result = _jobs.Values
            .OrderByDescending(j => j.PublishedAt)
            .Take(limit)
            .ToList();

        return Task.FromResult(result);
    }

    public void Seed(params JobPosting[] jobs)
    {
        foreach (var job in jobs)
            _jobs[job.Id] = job;
    }
}

/// <summary>Almacén que falla al inicializar: el arranque NO debe caerse por esto.</summary>
public sealed class BrokenJobStore : IJobStore
{
    public Task InitializeAsync(CancellationToken ct = default) =>
        throw new IOException("sqlite bloqueado (simulado)");

    public Task<int> UpsertAsync(IEnumerable<JobPosting> jobs, CancellationToken ct = default) => Task.FromResult(0);

    public Task<IReadOnlyList<JobPosting>> GetRecentAsync(int limit = 500, CancellationToken ct = default) =>
        throw new IOException("sqlite bloqueado (simulado)");
}
