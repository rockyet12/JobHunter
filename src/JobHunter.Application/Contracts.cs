using JobHunter.Domain;

namespace JobHunter.Application;

public sealed class JobSourceOptions
{
    public bool IncludeRemotive { get; set; } = true;
    public bool IncludeJobicy { get; set; } = true;
    public bool IncludeArbeitnow { get; set; } = true;
    public bool IncludeHimalayas { get; set; } = true;
    public bool IncludeRemoteOk { get; set; } = true;
    public int MaxPerSource { get; set; } = 120;
    public string UserAgent { get; set; } = "JobHunter/1.0 (portfolio job radar)";
}

public sealed class SearchOptions
{
    public int MinScore { get; set; }
    public IReadOnlyList<string> RequiredRegions { get; set; } = ["Worldwide", "LATAM"];
    public bool RemoteOnly { get; set; } = true;
    public int MaxResults { get; set; } = 50;
}

public interface IJobSource
{
    string Name { get; }
    Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default);
}

public interface IProfileProvider
{
    string Describe();
    Task<CandidateProfile?> LoadAsync(CancellationToken ct = default);
}

public interface IMatchScorer
{
    MatchScore Score(JobPosting job, CandidateProfile profile);
}

/// <summary>
/// Suma evidencia externa (GitHub, LinkedIn) al perfil del portfolio antes de puntuar.
/// Recibe el perfil ya cargado y devuelve una copia enriquecida: si la evidencia no existe
/// o no se puede leer, devuelve el mismo perfil sin inventar nada.
/// </summary>
public interface IProfileEnricher
{
    string Name { get; }

    Task<CandidateProfile> EnrichAsync(CandidateProfile profile, CancellationToken ct = default);
}

public interface IJobStore
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<int> UpsertAsync(IEnumerable<JobPosting> jobs, CancellationToken ct = default);
    Task<IReadOnlyList<JobPosting>> GetRecentAsync(int limit = 500, CancellationToken ct = default);
}

public interface IReportWriter
{
    string Extension { get; }
    Task WriteAsync(SearchReport report, Stream target, CancellationToken ct = default);
}
