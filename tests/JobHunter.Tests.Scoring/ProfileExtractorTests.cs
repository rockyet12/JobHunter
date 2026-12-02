using System.Diagnostics;
using System.Text.Json;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Prueba del extractor <c>tools/profile.mjs</c> de punta a punta: se ejecuta Node sobre un
/// <c>content.ts</c> mínimo escrito en un directorio temporal y se valida el JSON resultante
/// contra el contrato (camelCase y enums como string). Sin red.
/// </summary>
public sealed class ProfileExtractorTests : IDisposable
{
    private readonly string _workDirectory;

    public ProfileExtractorTests()
    {
        _workDirectory = Path.Combine(Path.GetTempPath(), "jobhunter-extractor-" + Guid.NewGuid().ToString("N"));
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

    private const string Fixture = """
        export type L = Record<"es" | "en", string>;

        const L = (es: string, en: string) => ({ es, en });

        export const profile = {
          name: "Roque J. Rivas",
          role: L("Desarrollador Full Stack · Docente", "Full Stack Developer · Teacher"),
          location: L("Buenos Aires, Argentina · Remoto", "Buenos Aires, Argentina · Remote"),
        };

        export const skills = [
          {
            title: L("Backend", "Backend"),
            icon: "server",
            items: ["C#", ".NET 9 / 10", "ASP.NET Core"],
            note: L("APIs", "APIs"),
          },
          {
            title: L("Frontend", "Frontend"),
            icon: "browser",
            items: ["React 19", "Next.js 16", "TypeScript"],
            note: L("UI", "UI"),
          },
        ];

        export const projects = [
          {
            slug: "repolens",
            name: "RepoLens",
            tagline: L("Auditoría determinística de repositorios.", "Deterministic repository auditing."),
            summary: L("resumen", "summary"),
            status: L("Publicado", "Published"),
            statusTone: "active",
            stack: [".NET 10", "React 19"],
            highlights: [L("Motor de reglas determinístico.", "Deterministic rule engine.")],
          },
        ];

        export const otherProjects = [
          {
            name: "Inventario",
            description: L("API de inventario en capas.", "Layered inventory API."),
            stack: [".NET", "C#"],
          },
        ];

        export const teaching = {
          role: L("Docente", "Teacher"),
          place: L("Escuela", "School"),
        };

        export const experience = [
          {
            role: L("Desarrollador Full Stack", "Full Stack Developer"),
            org: L("Proyectos personales", "Personal projects"),
            period: L("2023 — Actualidad", "2023 — Present"),
            current: true,
            bullets: [L("Desarrollo full stack.", "Full stack development.")],
            kind: "dev",
          },
        ];

        export const education = [
          { title: L("Técnico en Computación", "Computer Technician"), org: L("ET12", "ET12"), period: L("2019 — 2025", "2019 — 2025"), status: "done" },
        ];

        export const languages = [
          { name: L("Español", "Spanish"), level: L("Nativo", "Native") },
        ];

        export const availability = {
          title: L("Disponibilidad", "Availability"),
          items: [
            { label: L("Modalidad", "Work mode"), value: L("100% remoto", "100% remote") },
            { label: L("Zona horaria", "Time zone"), value: L("GMT-3", "GMT-3") },
          ],
        };

        export const about = {
          lead: L("Desarrollador full stack con .NET y React.", "Full stack developer with .NET and React."),
          body: L("Backend en capas y frontend en React.", "Layered backend and React frontend."),
          facts: [
            { label: L("Experiencia", "Experience"), value: L("6+ años", "6+ years") },
          ],
          values: [],
        };

        export const softSkills = [L("Trabajo en equipo", "Teamwork")];
        """;

    // ---------------------------------------------------------------- tests

    [Fact]
    public async Task Extractor_WritesCamelCaseContractFromFixture()
    {
        var sourcePath = Path.Combine(_workDirectory, "content.ts");
        await File.WriteAllTextAsync(sourcePath, Fixture);
        var outputPath = Path.Combine(_workDirectory, "out", "profile.json");

        var result = await RunExtractorAsync(sourcePath, outputPath);

        Assert.True(result.ExitCode == 0, $"El extractor falló. stdout: {result.Stdout}\nstderr: {result.Stderr}");
        Assert.True(File.Exists(outputPath), "No se generó profile.json.");

        var json = await File.ReadAllTextAsync(outputPath);
        Assert.Contains("\"name\"", json);
        Assert.Contains("\"skillGroups\"", json);
        Assert.Contains("\"yearsExperience\"", json);
        Assert.Contains("\"preferredTitles\"", json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("Roque J. Rivas", root.GetProperty("name").GetString());
        Assert.Equal("Desarrollador Full Stack · Docente", root.GetProperty("headline").GetString());
        Assert.Equal("Buenos Aires, Argentina · Remoto", root.GetProperty("location").GetString());
        Assert.Equal(-180, root.GetProperty("utcOffsetMinutes").GetInt32());
        Assert.Equal(6, root.GetProperty("yearsExperience").GetInt32());
        Assert.Equal("America/Argentina/Buenos_Aires", root.GetProperty("timeZoneId").GetString());

        var groups = root.GetProperty("skillGroups");
        Assert.Equal(3, groups.GetArrayLength()); // Backend, Frontend y blandas
        Assert.Equal("Backend", groups[0].GetProperty("title").GetString());
        Assert.Equal(["C#", ".NET 9 / 10", "ASP.NET Core"], ReadStrings(groups[0].GetProperty("items")));

        var projects = root.GetProperty("projects");
        Assert.Equal(2, projects.GetArrayLength()); // projects + otherProjects
        Assert.Equal("RepoLens", projects[0].GetProperty("name").GetString());
        Assert.Equal("Auditoría determinística de repositorios.", projects[0].GetProperty("tagline").GetString());
        Assert.Equal([".NET 10", "React 19"], ReadStrings(projects[0].GetProperty("stack")));
        Assert.Equal(["Motor de reglas determinístico."], ReadStrings(projects[0].GetProperty("highlights")));
        Assert.Equal("Inventario", projects[1].GetProperty("name").GetString());

        var titles = ReadStrings(root.GetProperty("preferredTitles"));
        Assert.Contains("Desarrollador Full Stack", titles);
        Assert.Contains("Full Stack Developer", titles);

        var availability = root.GetProperty("availability");
        Assert.Equal(2, availability.GetArrayLength());
        Assert.Equal("Modalidad", availability[0].GetProperty("label").GetString());
        Assert.Equal("100% remoto", availability[0].GetProperty("value").GetString());

        Assert.Equal(["Español (Nativo)"], ReadStrings(root.GetProperty("languages")));
    }

    [Fact]
    public async Task Extractor_Output_DeserializesIntoCandidateProfile()
    {
        var sourcePath = Path.Combine(_workDirectory, "content.ts");
        await File.WriteAllTextAsync(sourcePath, Fixture);
        var outputPath = Path.Combine(_workDirectory, "profile-contract.json");

        var result = await RunExtractorAsync(sourcePath, outputPath);
        Assert.True(result.ExitCode == 0, result.Stderr);

        await using var stream = File.OpenRead(outputPath);
        var profile = await JsonSerializer.DeserializeAsync<CandidateProfile>(stream, JobHunterJson.Contract);

        Assert.NotNull(profile);
        Assert.Equal("Roque J. Rivas", profile!.Name);
        Assert.Equal(6, profile.YearsExperience);
        // 3 skills de backend + 3 de frontend + 1 habilidad blanda.
        Assert.Equal(7, profile.AllSkills.Count());
        Assert.Equal(3, profile.SkillGroups.Count);
        Assert.NotEmpty(profile.PreferredTitles);
        Assert.Equal(2, profile.Availability.Count);
    }

    [Fact]
    public async Task Extractor_ReadsDataDirectoryFromEnvironment()
    {
        var sourcePath = Path.Combine(_workDirectory, "content.ts");
        await File.WriteAllTextAsync(sourcePath, Fixture);
        var dataDir = Path.Combine(_workDirectory, "env-data");
        Directory.CreateDirectory(dataDir);

        var result = await RunExtractorAsync(sourcePath, outputPath: null, dataDirectory: dataDir);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.True(File.Exists(Path.Combine(dataDir, "profile.json")));
    }

    [Fact]
    public async Task Extractor_MissingSource_FailsWithClearMessage()
    {
        var missing = Path.Combine(_workDirectory, "no-existe.ts");

        var result = await RunExtractorAsync(missing, Path.Combine(_workDirectory, "x.json"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("no existe", result.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(missing, result.Stderr);
    }

    // ---------------------------------------------------------------- helpers

    private static IEnumerable<string> ReadStrings(JsonElement element) =>
        element.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();

    private async Task<ProcessResult> RunExtractorAsync(string sourcePath, string? outputPath, string? dataDirectory = null)
    {
        var script = LocateScript();

        var startInfo = new ProcessStartInfo("node")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _workDirectory,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(script);
        startInfo.ArgumentList.Add(sourcePath);
        if (outputPath is not null)
        {
            startInfo.ArgumentList.Add("--out=" + outputPath);
        }

        startInfo.Environment["JOBHUNTER_DATA_DIR"] = dataDirectory ?? Path.Combine(_workDirectory, "data");
        startInfo.Environment.Remove("NODE_OPTIONS");

        using var process = Process.Start(startInfo)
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
            throw new InvalidOperationException("El extractor no terminó en 60s.");
        }

        return new ProcessResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>Ubica <c>tools/profile.mjs</c> a partir de la raíz del repositorio.</summary>
    private static string LocateScript()
    {
        var script = Path.Combine(Build.RepoRoot(), "tools", "profile.mjs");
        if (!File.Exists(script))
            throw new InvalidOperationException($"No existe el extractor: {script}");

        return script;
    }

    private readonly record struct ProcessResult(int ExitCode, string Stdout, string Stderr);
}
