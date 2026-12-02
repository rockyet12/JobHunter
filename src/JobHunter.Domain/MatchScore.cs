namespace JobHunter.Domain;

public sealed record MatchScore(
    int Total,
    int SkillPoints,
    int TitlePoints,
    int RemotePoints,
    int SeniorityPoints,
    int FreshnessPoints,
    IReadOnlyList<string> MatchedSkills,
    IReadOnlyList<string> MissingSkills,
    FitVerdict Verdict,
    bool IsEligible)
{
    public static MatchScore Empty(string verdict = "Sin evaluar") => new(
        0, 0, 0, 0, 0, 0, [], [], FitVerdict.Skip, false);
}

public sealed record ScoredJob(JobPosting Job, MatchScore Score);

public sealed class SearchReport
{
    public required DateTimeOffset GeneratedAt { get; init; }
    public required CandidateProfile Profile { get; init; }
    public IReadOnlyList<SourceRun> Sources { get; init; } = [];
    public IReadOnlyList<ScoredJob> Jobs { get; init; } = [];

    public IEnumerable<ScoredJob> Eligible => Jobs.Where(j => j.Score.IsEligible);
    public int EligibleCount => Jobs.Count(j => j.Score.IsEligible);
    public int DiscardedCount => Jobs.Count(j => !j.Score.IsEligible);
    public int StrongFitCount => Jobs.Count(j => j.Score.Verdict == FitVerdict.StrongFit);
}

public sealed record SourceRun(string Source, int Found, bool Ok, string? Error);
