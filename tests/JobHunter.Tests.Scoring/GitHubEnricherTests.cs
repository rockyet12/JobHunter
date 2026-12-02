using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;
using Microsoft.Extensions.Configuration;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Enricher de GitHub: sin archivo o con JSON roto devuelve el mismo perfil (la búsqueda nunca se
/// rompe), con archivo válido mapea el snapshot completo y suma lenguajes sin duplicar.
/// Todo con archivos temporales: sin red.
/// </summary>
public sealed class GitHubEnricherTests : IDisposable
{
    private readonly string _directory;

    public GitHubEnricherTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "jobhunter-github-" + Guid.NewGuid().ToString("N"));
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
          "login": "rockyet12",
          "url": "https://github.com/rockyet12",
          "repositories": [
            {
              "name": "RepoLens",
              "url": "https://github.com/rockyet12/RepoLens",
              "description": "Auditoría determinística de repositorios con un score 0-100.",
              "languages": ["C#", "TypeScript"],
              "stars": 3,
              "isFork": false,
              "pushedAt": "2026-03-14T10:00:00+00:00"
            },
            {
              "name": "viejo-fork",
              "url": "https://github.com/rockyet12/viejo-fork",
              "description": null,
              "languages": [],
              "stars": 0,
              "isFork": true,
              "pushedAt": null
            }
          ],
          "languages": { "C#": 4096, "TypeScript": 1024, "Español": 10 },
          "fetchedAt": "2026-03-15T12:00:00+00:00"
        }
        """;

    // ---------------------------------------------------------------- archivo ausente / roto

    [Fact]
    public void Name_IsGitHub() => Assert.Equal("GitHub", new GitHubEnricher(Path.Combine(_directory, "x.json")).Name);

    [Fact]
    public async Task EnrichAsync_WithoutFile_ReturnsTheSameProfile()
    {
        var profile = Build.Profile();
        var enricher = new GitHubEnricher(Path.Combine(_directory, "no-existe.json"));

        var enriched = await enricher.EnrichAsync(profile);

        Assert.Same(profile, enriched);
        Assert.Null(enriched.GitHub);
    }

    [Fact]
    public async Task EnrichAsync_WithCorruptJson_ReturnsTheSameProfileWithoutThrowing()
    {
        var path = Path.Combine(_directory, "roto.json");
        await File.WriteAllTextAsync(path, "{ esto no es json");

        var profile = Build.Profile();
        var enriched = await new GitHubEnricher(path).EnrichAsync(profile);

        Assert.Same(profile, enriched);
        Assert.Null(enriched.GitHub);
    }

    [Fact]
    public async Task EnrichAsync_WithoutLogin_ReturnsTheSameProfile()
    {
        var path = Path.Combine(_directory, "sin-login.json");
        await File.WriteAllTextAsync(path, """
            { "login": "", "url": "", "repositories": [], "languages": {}, "fetchedAt": "2026-03-15T12:00:00+00:00" }
            """);

        var profile = Build.Profile();
        var enriched = await new GitHubEnricher(path).EnrichAsync(profile);

        Assert.Same(profile, enriched);
    }

    // ---------------------------------------------------------------- archivo válido

    [Fact]
    public async Task EnrichAsync_WithValidFile_MapsTheWholeSnapshot()
    {
        var path = await WriteSnapshotAsync("github.json");
        var profile = Build.Profile();

        var enriched = await new GitHubEnricher(path).EnrichAsync(profile);

        // Es una copia: el perfil original queda intacto.
        Assert.NotSame(profile, enriched);
        Assert.Null(profile.GitHub);
        Assert.Equal(profile.Name, enriched.Name);
        Assert.Equal(profile.Headline, enriched.Headline);
        Assert.Same(profile.SkillGroups, enriched.SkillGroups);

        var gitHub = Assert.IsType<GitHubSnapshot>(enriched.GitHub);
        Assert.Equal("rockyet12", gitHub.Login);
        Assert.Equal("https://github.com/rockyet12", gitHub.Url);
        Assert.Equal(DateTimeOffset.Parse("2026-03-15T12:00:00+00:00"), gitHub.FetchedAt);

        Assert.Equal(2, gitHub.Repositories.Count);

        var repoLens = gitHub.Repositories[0];
        Assert.Equal("RepoLens", repoLens.Name);
        Assert.Equal("https://github.com/rockyet12/RepoLens", repoLens.Url);
        Assert.Equal("Auditoría determinística de repositorios con un score 0-100.", repoLens.Description);
        Assert.Equal(["C#", "TypeScript"], repoLens.Languages);
        Assert.Equal(3, repoLens.Stars);
        Assert.False(repoLens.IsFork);
        Assert.Equal(DateTimeOffset.Parse("2026-03-14T10:00:00+00:00"), repoLens.PushedAt);

        // Lo que la API no devuelve queda nulo o vacío, nunca inventado.
        var fork = gitHub.Repositories[1];
        Assert.Null(fork.Description);
        Assert.Empty(fork.Languages);
        Assert.Null(fork.PushedAt);
        Assert.True(fork.IsFork);

        Assert.Equal(3, gitHub.Languages.Count);
        Assert.Equal(4096, gitHub.Languages["C#"]);
    }

    [Fact]
    public async Task EnrichAsync_AddsMissingGitHubLanguagesOnly()
    {
        var path = await WriteSnapshotAsync("github.json");
        var profile = Build.Profile(); // Languages: Español, Inglés

        var enriched = await new GitHubEnricher(path).EnrichAsync(profile);

        Assert.Equal(["Español", "Inglés", "C#", "TypeScript"], enriched.Languages);
        Assert.Equal(["Español", "Inglés"], profile.Languages); // el original no se muta
        // Los SkillGroups puntúan: no se tocan nunca.
        Assert.Same(profile.SkillGroups, enriched.SkillGroups);
    }

    [Fact]
    public async Task EnrichAsync_KeepsLanguagesWithoutDuplicates()
    {
        var path = await WriteSnapshotAsync("github.json");
        var profile = new CandidateProfile
        {
            Name = "Roque J. Rivas",
            Languages = ["C# (Avanzado)", "español"]
        };

        var enriched = await new GitHubEnricher(path).EnrichAsync(profile);

        // "C# (Avanzado)" ya cubre C# y "español" ya cubre Español.
        Assert.Equal(["C# (Avanzado)", "español", "TypeScript"], enriched.Languages);
    }

    [Fact]
    public async Task EnrichAsync_ReadsTheFileOnceAndCachesIt()
    {
        var path = await WriteSnapshotAsync("github.json");
        var enricher = new GitHubEnricher(path);

        var first = await enricher.EnrichAsync(Build.Profile());
        var second = await enricher.EnrichAsync(Build.Profile());

        Assert.Same(first.GitHub, second.GitHub);
    }

    // ---------------------------------------------------------------- rutas y DI

    [Fact]
    public void DefaultConstructor_UsesTheRepositoryDataFolder()
    {
        var enricher = new GitHubEnricher();

        Assert.Equal(Path.Combine(RepoPaths.Data, "github.json"), enricher.SnapshotPath);
    }

    [Fact]
    public void AddJobHunterCore_RegistersBothEnrichersOnce()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        var services = new ServiceCollection();
        services.AddJobHunterCore(configuration);
        services.AddJobHunterCore(configuration);

        using var provider = services.BuildServiceProvider();
        var enrichers = provider.GetServices<IProfileEnricher>().ToList();

        Assert.Equal(["GitHub", "LinkedIn"], enrichers.Select(e => e.Name));
        Assert.Single(provider.GetServices<IProfileProvider>());
    }

    private async Task<string> WriteSnapshotAsync(string fileName)
    {
        var path = Path.Combine(_directory, fileName);
        await File.WriteAllTextAsync(path, Snapshot);

        // El JSON debe respetar el contrato camelCase: si no, el test falla acá y no más adelante.
        var parsed = JsonSerializer.Deserialize<GitHubSnapshot>(
            await File.ReadAllTextAsync(path), JobHunterJson.Contract);
        Assert.NotNull(parsed);

        return path;
    }
}
