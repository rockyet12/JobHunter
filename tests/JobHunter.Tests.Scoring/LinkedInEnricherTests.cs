using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Enricher de LinkedIn: sin archivo o con JSON roto devuelve el mismo perfil, con archivo válido
/// mapea el snapshot y suma skills sin duplicar las que ya declara el perfil (y sin tocar los
/// SkillGroups, que son los que puntúan). Sin red: LinkedIn no se scrapea.
/// </summary>
public sealed class LinkedInEnricherTests : IDisposable
{
    private readonly string _directory;

    public LinkedInEnricherTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "jobhunter-linkedin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Limpieza best-effort.
        }
    }

    private const string Snapshot = """
        {
          "url": "https://www.linkedin.com/in/roque-rivas-777-rg",
          "headline": "Desarrollador Full Stack · Docente",
          "skills": ["C#", "React", "Entity Framework Core", "Docker", "react", "  "],
          "positions": [
            "Desarrollador Full Stack · Acme (2023-01 - 2025-06)",
            "Docente · ET12 (2022-03)"
          ],
          "updatedAt": "2026-03-15T12:00:00+00:00"
        }
        """;

    // ---------------------------------------------------------------- archivo ausente / roto

    [Fact]
    public void Name_IsLinkedIn() =>
        Assert.Equal("LinkedIn", new LinkedInEnricher(Path.Combine(_directory, "x.json")).Name);

    [Fact]
    public async Task EnrichAsync_WithoutFile_ReturnsTheSameProfile()
    {
        var profile = Build.Profile();
        var enriched = await new LinkedInEnricher(Path.Combine(_directory, "no-existe.json"))
            .EnrichAsync(profile);

        Assert.Same(profile, enriched);
        Assert.Null(enriched.LinkedIn);
    }

    [Fact]
    public async Task EnrichAsync_WithCorruptJson_ReturnsTheSameProfileWithoutThrowing()
    {
        var path = Path.Combine(_directory, "roto.json");
        await File.WriteAllTextAsync(path, "{ \"url\": ");

        var profile = Build.Profile();
        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        Assert.Same(profile, enriched);
        Assert.Null(enriched.LinkedIn);
    }

    [Fact]
    public async Task EnrichAsync_WithEmptyUrl_ReturnsTheSameProfile()
    {
        var path = Path.Combine(_directory, "sin-url.json");
        await File.WriteAllTextAsync(path, """
            { "url": "", "headline": null, "skills": [], "positions": [], "updatedAt": null }
            """);

        var profile = Build.Profile();
        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        Assert.Same(profile, enriched);
    }

    // ---------------------------------------------------------------- archivo válido

    [Fact]
    public async Task EnrichAsync_WithValidFile_MapsTheWholeSnapshot()
    {
        var path = await WriteSnapshotAsync();
        var profile = Build.Profile();

        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        Assert.NotSame(profile, enriched);
        Assert.Null(profile.LinkedIn);

        var linkedIn = Assert.IsType<LinkedInSnapshot>(enriched.LinkedIn);
        Assert.Equal("https://www.linkedin.com/in/roque-rivas-777-rg", linkedIn.Url);
        Assert.Equal("Desarrollador Full Stack · Docente", linkedIn.Headline);
        Assert.Equal(6, linkedIn.Skills.Count);
        Assert.Equal(["C#", "React", "Entity Framework Core", "Docker", "react", "  "], linkedIn.Skills);
        Assert.Equal(2, linkedIn.Positions.Count);
        Assert.Equal("Docente · ET12 (2022-03)", linkedIn.Positions[1]);
        Assert.Equal(DateTimeOffset.Parse("2026-03-15T12:00:00+00:00"), linkedIn.UpdatedAt);
    }

    [Fact]
    public async Task EnrichAsync_AddsOnlySkillsThatTheProfileDoesNotDeclare()
    {
        var path = await WriteSnapshotAsync();
        var profile = Build.Profile(("Backend", ["C#", "React 19", "ASP.NET Core"]));

        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        // "C#" y "React" ya están (React 19 se compara por su forma canónica) y el blanco se descarta.
        Assert.Equal(["Español", "Inglés", "Entity Framework Core", "Docker"], enriched.Languages);
    }

    [Fact]
    public async Task EnrichAsync_NeverTouchesScoringSkillGroups()
    {
        var path = await WriteSnapshotAsync();
        var profile = Build.Profile(("Backend", ["C#"]));

        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        // El scoring no puede cambiar por la evidencia externa.
        Assert.Same(profile.SkillGroups, enriched.SkillGroups);
        Assert.Single(enriched.SkillGroups);
        Assert.Equal(["C#"], enriched.AllSkills);
        Assert.DoesNotContain("Entity Framework Core", enriched.AllSkills);
    }

    [Fact]
    public async Task EnrichAsync_DeduplicatesSkillsWithDifferentCasingOrVersion()
    {
        var path = Path.Combine(_directory, "dedupe.json");
        await File.WriteAllTextAsync(path, """
            {
              "url": "https://www.linkedin.com/in/roque-rivas-777-rg",
              "headline": null,
              "skills": ["REACT", "react 19", ".NET 9 / 10", "c sharp", "TypeScript", "TypeScript"],
              "positions": [],
              "updatedAt": null
            }
            """);

        var profile = new CandidateProfile
        {
            Name = "Roque J. Rivas",
            Languages = ["Español (Nativo)", "Inglés (Técnico)"],
            SkillGroups = [new SkillGroup("Backend", ["React 19", ".NET 9 / 10", "C#"])]
        };

        var enriched = await new LinkedInEnricher(path).EnrichAsync(profile);

        // sólo TypeScript es nueva; el resto ya está en sus formas canónicas.
        Assert.Equal(["Español (Nativo)", "Inglés (Técnico)", "TypeScript"], enriched.Languages);
    }

    [Fact]
    public async Task EnrichAsync_ReadsTheFileOnceAndCachesIt()
    {
        var path = await WriteSnapshotAsync();
        var enricher = new LinkedInEnricher(path);

        var first = await enricher.EnrichAsync(Build.Profile());
        var second = await enricher.EnrichAsync(Build.Profile());

        Assert.Same(first.LinkedIn, second.LinkedIn);
    }

    // ---------------------------------------------------------------- rutas y DI

    [Fact]
    public void DefaultConstructor_UsesTheRepositoryDataFolder()
    {
        var enricher = new LinkedInEnricher();

        Assert.Equal(Path.Combine(RepoPaths.Data, "linkedin.json"), enricher.SnapshotPath);
    }

    [Fact]
    public void AddJobHunterCore_RegistersTheEnricherUnderTheLinkedInName()
    {
        var services = new ServiceCollection();
        services.AddJobHunterCore(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build());

        using var provider = services.BuildServiceProvider();
        var enrichers = provider.GetServices<IProfileEnricher>().ToList();

        Assert.Single(enrichers, e => e.Name == "LinkedIn");
        Assert.Single(enrichers, e => e is LinkedInEnricher);
    }

    private async Task<string> WriteSnapshotAsync()
    {
        var path = Path.Combine(_directory, "linkedin.json");
        await File.WriteAllTextAsync(path, Snapshot);

        // El JSON debe respetar el contrato camelCase antes de probar el enricher.
        var parsed = JsonSerializer.Deserialize<LinkedInSnapshot>(
            await File.ReadAllTextAsync(path), JobHunterJson.Contract);
        Assert.NotNull(parsed);

        return path;
    }
}

/// <summary>
/// Herramienta <c>tools/linkedin.mjs</c> de punta a punta: parsea el CSV del export oficial
/// (comillas y comas internas incluidas), escribe el contrato y falla con un mensaje claro cuando
/// no hay export. Sin red: LinkedIn no se scrapea.
/// </summary>
public sealed class LinkedInExtractorTests : IDisposable
{
    private readonly string _workDirectory;

    public LinkedInExtractorTests()
    {
        _workDirectory = Path.Combine(Path.GetTempPath(), "jobhunter-linkedin-tool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_workDirectory)) Directory.Delete(_workDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Limpieza best-effort.
        }
    }

    [Fact]
    public async Task Extractor_ParsesTheOfficialExportIntoTheContract()
    {
        var export = Path.Combine(_workDirectory, "export");
        Directory.CreateDirectory(export);

        await File.WriteAllTextAsync(Path.Combine(export, "Skills.csv"), """
            Name
            C#
            .NET
            "Entity Framework, Core"
            React
            c#
            """);

        await File.WriteAllTextAsync(Path.Combine(export, "Positions.csv"), """
            Title,Company Name,Started On,Finished On
            "Desarrollador Full Stack, Senior",Acme,2023-01,2025-06
            Docente,ET12,2022-03,
            """);

        await File.WriteAllTextAsync(Path.Combine(export, "Profile.csv"), """
            First Name,Last Name,Headline
            Roque,Rivas,"Desarrollador Full Stack · Docente"
            """);

        var outputPath = Path.Combine(_workDirectory, "out", "linkedin.json");
        var result = await RunExtractorAsync($"--from={export}", $"--out={outputPath}");

        Assert.True(result.ExitCode == 0, $"stdout: {result.Stdout}\nstderr: {result.Stderr}");
        Assert.True(File.Exists(outputPath), "No se generó linkedin.json.");

        await using var stream = File.OpenRead(outputPath);
        var snapshot = await JsonSerializer.DeserializeAsync<LinkedInSnapshot>(stream, JobHunterJson.Contract);

        Assert.NotNull(snapshot);
        Assert.Equal("https://www.linkedin.com/in/roque-rivas-777-rg", snapshot!.Url);
        Assert.Equal("Desarrollador Full Stack · Docente", snapshot.Headline);
        // La coma dentro de las comillas no separa campos y "c#" duplicado se descarta.
        Assert.Equal(["C#", ".NET", "Entity Framework, Core", "React"], snapshot.Skills);
        Assert.Equal(2, snapshot.Positions.Count);
        Assert.Equal("Desarrollador Full Stack, Senior · Acme (2023-01 - 2025-06)", snapshot.Positions[0]);
        Assert.NotNull(snapshot.UpdatedAt);
    }

    [Fact]
    public async Task Extractor_WithoutExport_FailsWithInstructions()
    {
        var missing = Path.Combine(_workDirectory, "no-existe");

        var result = await RunExtractorAsync($"--from={missing}", $"--out={Path.Combine(_workDirectory, "x.json")}");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("export", result.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Data privacy", result.Stderr);
        Assert.Contains("linkedin-export", result.Stderr);
        Assert.False(File.Exists(Path.Combine(_workDirectory, "x.json")));
    }

    private async Task<ProcessResult> RunExtractorAsync(params string[] arguments)
    {
        var script = Path.Combine(Build.RepoRoot(), "tools", "linkedin.mjs");
        Assert.True(File.Exists(script), $"No existe la herramienta: {script}");

        var startInfo = new System.Diagnostics.ProcessStartInfo("node")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _workDirectory,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(script);
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        startInfo.Environment["JOBHUNTER_DATA_DIR"] = Path.Combine(_workDirectory, "data");
        startInfo.Environment.Remove("NODE_OPTIONS");

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("No se pudo iniciar node.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ya terminó */ }
            throw new InvalidOperationException("La herramienta no terminó en 60s.");
        }

        return new ProcessResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private readonly record struct ProcessResult(int ExitCode, string Stdout, string Stderr);
}
