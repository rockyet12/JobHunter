using JobHunter.Domain;

namespace JobHunter.Application;

public sealed class SearchRunner(
    IEnumerable<IJobSource> sources,
    IProfileProvider profileProvider,
    IMatchScorer scorer,
    SearchOptions options)
{
    public async Task<SearchReport> RunAsync(CancellationToken ct = default)
    {
        var profile = await profileProvider.LoadAsync(ct);
        if (profile is null)
            throw new InvalidOperationException(
                "No candidate profile found. Build it with tools/profile.mjs (or place data/profile.json).");

        var sourceRuns = new List<SourceRun>();
        var collected = new Dictionary<string, JobPosting>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in sources)
        {
            try
            {
                var jobs = await source.FetchAsync(ct);
                sourceRuns.Add(new SourceRun(source.Name, jobs.Count, true, null));
                foreach (var job in jobs)
                    collected.TryAdd(job.Id, job);
            }
            catch (Exception ex)
            {
                sourceRuns.Add(new SourceRun(source.Name, 0, false, ex.Message));
            }
        }

        var scored = collected.Values
            .Where(j => !options.RemoteOnly || j.IsRemote)
            .Select(j => new ScoredJob(j, scorer.Score(j, profile)))
            .Where(s => s.Score.IsEligible && s.Score.Total >= options.MinScore)
            .OrderByDescending(s => s.Score.Total)
            .ThenByDescending(s => s.Job.PublishedAt)
            .Take(options.MaxResults)
            .ToList();

        return new SearchReport
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Profile = profile,
            Sources = sourceRuns,
            Jobs = scored
        };
    }
}
