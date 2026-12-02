using System.Text.Json;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Provider de perfil: lee el contrato camelCase, cachea en memoria y devuelve <c>null</c>
/// (sin excepción) cuando el archivo todavía no existe.
/// </summary>
public sealed class JsonProfileProviderTests : IDisposable
{
    private readonly string _directory;

    public JsonProfileProviderTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "jobhunter-profile-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void Describe_ReturnsTheResolvedPath()
    {
        var path = Path.Combine(_directory, "profile.json");
        var provider = new JsonProfileProvider(path);

        Assert.Equal(Path.GetFullPath(path), provider.Describe());
        Assert.Equal(Path.GetFullPath(path), provider.ProfilePath);
    }

    [Fact]
    public async Task LoadAsync_ReturnsNull_WhenTheFileDoesNotExist()
    {
        var provider = new JsonProfileProvider(Path.Combine(_directory, "no-existe.json"));

        Assert.Null(await provider.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_ReadsCamelCaseContract()
    {
        var path = Path.Combine(_directory, "profile.json");
        await File.WriteAllTextAsync(path, """
            {
              "name": "Roque J. Rivas",
              "headline": "Desarrollador Full Stack · Docente",
              "location": "Buenos Aires, Argentina · Remoto",
              "timeZoneId": "America/Argentina/Buenos_Aires",
              "utcOffsetMinutes": -180,
              "yearsExperience": 6,
              "skillGroups": [
                { "title": "Backend", "items": ["C#", ".NET 9 / 10"] }
              ],
              "projects": [
                { "name": "RepoLens", "tagline": "Auditoría", "stack": [".NET 10"], "highlights": ["38 tests"] }
              ],
              "preferredTitles": ["Full Stack Developer"],
              "availability": [{ "label": "Modalidad", "value": "100% remoto" }],
              "languages": ["Español"]
            }
            """);

        var provider = new JsonProfileProvider(path);
        var profile = await provider.LoadAsync();

        Assert.NotNull(profile);
        Assert.Equal("Roque J. Rivas", profile!.Name);
        Assert.Equal(6, profile.YearsExperience);
        Assert.Equal(-180, profile.UtcOffsetMinutes);
        Assert.Equal(2, profile.AllSkills.Count());
        Assert.Single(profile.Projects);
        Assert.Equal("Auditoría", profile.Projects[0].Tagline);
        Assert.Single(profile.Availability);
    }

    [Fact]
    public async Task LoadAsync_CachesInMemory()
    {
        var path = Path.Combine(_directory, "cache.json");
        await File.WriteAllTextAsync(path, Minimal("Primero"));

        var provider = new JsonProfileProvider(path);
        var first = await provider.LoadAsync();

        await File.WriteAllTextAsync(path, Minimal("Segundo"));
        var second = await provider.LoadAsync();

        Assert.Same(first, second);
        Assert.Equal("Primero", second!.Headline);

        provider.Invalidate();
        var third = await provider.LoadAsync();
        Assert.Equal("Segundo", third!.Headline);
    }

    [Fact]
    public async Task LoadAsync_AfterInvalidate_AllowsAReloadAfterTheFileAppears()
    {
        var path = Path.Combine(_directory, "late.json");
        var provider = new JsonProfileProvider(path);

        Assert.Null(await provider.LoadAsync());

        await File.WriteAllTextAsync(path, Minimal("Apareció"));
        // Sin Invalidar el null también queda cacheado, que es lo esperado del contrato.
        Assert.Null(await provider.LoadAsync());

        provider.Invalidate();
        Assert.NotNull(await provider.LoadAsync());
    }

    [Fact]
    public async Task LoadAsync_InvalidJson_FailsWithAClearMessage()
    {
        var path = Path.Combine(_directory, "broken.json");
        await File.WriteAllTextAsync(path, "{ esto no es json");

        var provider = new JsonProfileProvider(path);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.LoadAsync());
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void DefaultConstructor_UsesTheRepositoryDataFolder()
    {
        var provider = new JsonProfileProvider();

        Assert.Equal(Path.Combine(RepoPaths.Data, "profile.json"), provider.Describe());
    }

    private static string Minimal(string headline) => JsonSerializer.Serialize(new
    {
        name = "Roque J. Rivas",
        headline,
        skillGroups = Array.Empty<object>(),
        projects = Array.Empty<object>(),
        preferredTitles = Array.Empty<string>(),
        availability = Array.Empty<object>(),
        languages = Array.Empty<string>()
    });
}
