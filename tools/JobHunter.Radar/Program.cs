using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Radar;

/// <summary>
/// Punto de entrada del radar: corre la búsqueda real una vez, sin servidor, y deja un sitio
/// estático en <c>site/</c> que GitHub Pages publica tal cual.
///
/// Sale con código 1 si no hay perfil (no se puede puntuar sin él) o si algo revienta; los
/// errores de red de una fuente no son fatales: se reportan y la corrida sigue.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        RadarOptions options;
        try
        {
            options = RadarOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            Console.Error.WriteLine();
            Console.Error.WriteLine(RadarOptions.Usage);
            return 2;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(RadarOptions.Usage);
            return 0;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));

        try
        {
            return await RunAsync(options, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Error: el radar superó los 10 minutos y se canceló.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAsync(RadarOptions options, CancellationToken ct)
    {
        var repositoryRoot = RepoPaths.Root ?? Directory.GetCurrentDirectory();
        var dataDirectory = Path.GetFullPath(options.DataDirectory ?? Path.Combine(repositoryRoot, "data"));
        var outputDirectory = Path.GetFullPath(options.OutputDirectory is { Length: > 0 } outDir
            ? Path.Combine(repositoryRoot, outDir)
            : Path.Combine(repositoryRoot, "site"));

        Console.WriteLine($"JobHunter Radar · datos: {dataDirectory}");

        if (!Directory.Exists(dataDirectory))
        {
            Console.Error.WriteLine($"Error: no existe la carpeta de datos {dataDirectory}.");
            return 1;
        }

        // Evidencia: mismas rutas que usa la API, apuntando a la carpeta de datos elegida.
        var enrichers = new IProfileEnricher[]
        {
            new GitHubEnricher(Path.Combine(dataDirectory, "github.json")),
            new LinkedInEnricher(Path.Combine(dataDirectory, "linkedin.json"))
        };

        var profile = await RadarProfile.LoadAsync(dataDirectory, enrichers, ct).ConfigureAwait(false);
        if (profile is null)
        {
            Console.Error.WriteLine(
                $"Error: no hay perfil en {Path.Combine(dataDirectory, "profile.json")}. " +
                "Generalo con `node tools/profile.mjs` o pasá --data-dir=<ruta>.");
            return 1;
        }

        Console.WriteLine(
            $"Perfil: {profile.Name} · {profile.YearsExperience} años" +
            (profile.GitHub is { } gh ? $" · GitHub @{gh.Login} ({gh.Repositories.Count} repos)" : "") +
            (profile.LinkedIn is not null ? " · LinkedIn" : ""));

        var sourceOptions = new JobSourceOptions
        {
            IncludeRemotive = !options.DisabledSources.Contains("Remotive"),
            IncludeJobicy = !options.DisabledSources.Contains("Jobicy"),
            IncludeArbeitnow = !options.DisabledSources.Contains("Arbeitnow"),
            IncludeHimalayas = !options.DisabledSources.Contains("Himalayas"),
            IncludeRemoteOk = !options.DisabledSources.Contains("RemoteOk"),
            IncludeGreenhouse = !options.DisabledSources.Contains("Greenhouse"),
            IncludeAshby = !options.DisabledSources.Contains("Ashby")
        };

        var sources = BuildSources(sourceOptions);
        Console.WriteLine($"Fuentes: {string.Join(", ", sources.Select(s => s.Name))}");

        var runner = new SearchRunner(
            sources,
            new SingleProfileProvider(profile),
            new MatchScorer(),
            new SearchOptions
            {
                MinScore = options.MinScore,
                MaxResults = options.MaxResults,
                RemoteOnly = true,
                RequiredRegions = ["Worldwide", "LATAM", "Americas", "Argentina", "Brazil"]
            });

        var report = await runner.RunAsync(ct).ConfigureAwait(false);

        foreach (var run in report.Sources)
        {
            Console.WriteLine(run.Ok
                ? $"  {run.Source}: {run.Found} avisos"
                : $"  {run.Source}: sin respuesta ({run.Error})");
        }

        await SiteGenerator.WriteAsync(report, options, outputDirectory, ct).ConfigureAwait(false);

        var strong = report.Jobs.Count(j => j.Score.Verdict == FitVerdict.StrongFit);
        var good = report.Jobs.Count(j => j.Score.Verdict == FitVerdict.GoodFit);

        Console.WriteLine(
            $"OK · {report.Jobs.Count} avisos publicados ({strong} encaje fuerte, {good} buen encaje) " +
            $"· sitio en {Path.Combine(outputDirectory, "index.html")}");

        return 0;
    }

    private static IReadOnlyList<IJobSource> BuildSources(JobSourceOptions options)
    {
        var sources = new List<IJobSource>(7);
        if (options.IncludeRemotive) sources.Add(new RemotiveSource(options));
        if (options.IncludeJobicy) sources.Add(new JobicySource(options));
        if (options.IncludeArbeitnow) sources.Add(new ArbeitnowSource(options));
        if (options.IncludeHimalayas) sources.Add(new HimalayasSource(options));
        if (options.IncludeRemoteOk) sources.Add(new RemoteOkSource(options));
        if (options.IncludeGreenhouse) sources.Add(new GreenhouseSource(options));
        if (options.IncludeAshby) sources.Add(new AshbySource(options));
        return sources;
    }

    /// <summary>Proveedor trivial: el radar ya cargó y enriqueció el perfil una sola vez.</summary>
    private sealed class SingleProfileProvider(CandidateProfile profile) : IProfileProvider
    {
        public string Describe() => profile.Name;

        public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<CandidateProfile?>(profile);
    }
}
