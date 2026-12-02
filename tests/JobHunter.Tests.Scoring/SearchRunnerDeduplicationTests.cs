using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// El reporte no puede repetir la misma vacante una vez por board: RemoteOK y Jobicy comparten
/// la fuente de varios avisos, con ids distintos por fuente.
/// </summary>
public sealed class SearchRunnerDeduplicationTests
{
    private sealed class Source(string name, params JobPosting[] jobs) : IJobSource
    {
        public string Name => name;

        public Task<IReadOnlyList<JobPosting>> FetchAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobPosting>>(jobs);
    }

    private sealed class FixedProfile(CandidateProfile profile) : IProfileProvider
    {
        public string Describe() => profile.Name;

        public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<CandidateProfile?>(profile);
    }

    /// <summary>Scorer siempre elegible, para aislar la deduplicación del puntaje.</summary>
    private sealed class EligibleScorer : IMatchScorer
    {
        public MatchScore Score(JobPosting job, CandidateProfile profile) => new(
            Total: 70, SkillPoints: 30, TitlePoints: 15, RemotePoints: 15, SeniorityPoints: 5, FreshnessPoints: 5,
            MatchedSkills: ["C#"], MissingSkills: [], Verdict: FitVerdict.GoodFit, IsEligible: true);
    }

    private static JobPosting Job(string id, string source, string title, string company = "Truelogic") => new()
    {
        Id = id,
        Source = source,
        ExternalId = id,
        Title = title,
        Company = company,
        Url = "https://example.test/" + id,
        Regions = ["LATAM"],
        IsRemote = true,
        RemoteScope = RemoteScope.Latam,
        PublishedAt = Build.Now.AddDays(-1),
        FetchedAt = Build.Now
    };

    private static async Task<SearchReport> Run(params JobPosting[] jobs) =>
        await new SearchRunner(
            [new Source("todas", jobs)],
            new FixedProfile(Build.Profile()),
            new EligibleScorer(),
            new SearchOptions { MinScore = 0, MaxResults = 100 }).RunAsync();

    [Fact]
    public async Task SameVacancyOnTwoBoards_IsReportedOnce()
    {
        var report = await Run(
            Job("remoteok:1", "RemoteOK", "Senior Full-stack Engineer (React/Node) - Brazil/Remote"),
            Job("jobicy:2", "Jobicy", "Senior Full-stack Engineer (React/Node) - Mexico/Remote"));

        Assert.Single(report.Jobs);
    }

    [Fact]
    public async Task DifferentCompaniesWithSameTitle_BothSurvive()
    {
        var report = await Run(
            Job("a:1", "Jobicy", "Senior Software Engineer", company: "Acme"),
            Job("b:2", "RemoteOK", "Senior Software Engineer", company: "Globex"));

        Assert.Equal(2, report.Jobs.Count);
    }

    [Fact]
    public async Task GenuinelyDifferentRoles_AreAllKept()
    {
        var report = await Run(
            Job("1:1", "Jobicy", "Backend .NET Developer"),
            Job("1:2", "Jobicy", "Frontend React Developer"),
            Job("1:3", "Jobicy", "Data Engineer"));

        Assert.Equal(3, report.Jobs.Count);
    }

    [Fact]
    public async Task ATitleSuffixThatIsNotGeographic_IsNotStripped()
    {
        // "Part Time" no es ubicación: dos avisos distintos con ese sufijo no deben colapsar.
        var report = await Run(
            Job("1:1", "Jobicy", "Developer - Part Time"),
            Job("1:2", "Jobicy", "Developer - Night Shift"));

        Assert.Equal(2, report.Jobs.Count);
    }
}
