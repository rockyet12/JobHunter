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
            // Varias bolsas republican la misma vacante (RemoteOK y Jobicy comparten fuente).
            // Se queda la mejor puntuada de cada puesto, no una copia por board.
            .DistinctBy(s => DuplicateKey(s.Job), StringComparer.OrdinalIgnoreCase)
            // Primero lo que se puede abrir sin cuenta: los avisos con link directo al empleador.
            // El puntaje sigue siendo el criterio principal dentro de cada grupo.
            .OrderByDescending(s => s.Job.HasDirectEmployerLink)
            .ThenByDescending(s => s.Score.Total)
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

    /// <summary>
    /// Clave de deduplicación entre fuentes: empresa + título normalizados.
    ///
    /// El <c>Id</c> incluye la fuente (<c>jobicy:123</c>), así que sólo deduplica dentro de un board.
    /// La misma búsqueda en dos boards trae el mismo puesto con ids distintos; sin esto, el reporte
    /// muestra la misma vacante tres veces. Se normaliza para no depender de espacios ni mayúsculas
    /// ni de sufijos de ubicación al final del título ("... - Brazil/Remote").
    /// </summary>
    private static string DuplicateKey(JobPosting job) =>
        $"{Normalize(job.Company)}|{Normalize(StripLocationSuffix(job.Title))}";

    private static string Normalize(string? text) =>
        System.Text.RegularExpressions.Regex
            .Replace((text ?? string.Empty).ToLowerInvariant().Trim(), @"\s+", " ");

    /// <summary>
    /// Quita un sufijo de ubicación entre paréntesis o tras un guion al final del título,
    /// que las bolsas agregan por su cuenta ("Senior Dev - Brazil/Remote", "Senior Dev (LATAM)").
    /// No toca el título si el sufijo no parece geográfico.
    /// </summary>
    private static string StripLocationSuffix(string title)
    {
        var text = title.Trim();

        var direct = System.Text.RegularExpressions.Regex.Match(
            text, @"\s+[-–—]\s+[^-–—]{2,40}\s*$");
        if (direct.Success && LooksGeographic(direct.Value)) text = text[..direct.Index];

        var parenthetical = System.Text.RegularExpressions.Regex.Match(text, @"\s*\([^()]{2,30}\)\s*$");
        if (parenthetical.Success && LooksGeographic(parenthetical.Value)) text = text[..parenthetical.Index];

        return text.Trim();
    }

    private static readonly string[] GeoWords =
    [
        "remote", "remoto", "latam", "americas", "brazil", "brasil", "mexico", "méxico", "argentina",
        "usa", "us", "canada", "europe", "emea", "apac", "worldwide", "anywhere", "global", "only",
        "emea", "spain", "germany", "india", "uk", "chile", "colombia", "uruguay", "peru", "perú"
    ];

    private static bool LooksGeographic(string suffix)
    {
        var normalized = Normalize(suffix).Trim('(', ')', ' ', '-', '–', '—');
        foreach (var word in GeoWords)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(normalized, $@"(^|[^a-z]){System.Text.RegularExpressions.Regex.Escape(word)}([^a-z]|$)"))
                return true;
        }

        return false;
    }
}
