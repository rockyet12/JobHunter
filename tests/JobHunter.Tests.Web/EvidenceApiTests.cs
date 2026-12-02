using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobHunter.Domain;
using JobHunter.Tests.Web.Support;
using JobHunter.Web.Endpoints;

namespace JobHunter.Tests.Web;

/// <summary>
/// Evidencia externa en la API: flags aditivos en /api/health y snapshots en /api/profile.
/// Sin red: el host de test inyecta el perfil con snapshots desde Fakes.
/// </summary>
public sealed class EvidenceApiTests
{
    // La API serializa enums como strings y propiedades en camelCase.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /* ------------------------------------------------------------ /api/health */

    [Fact]
    public async Task Health_sin_perfil_marca_toda_la_evidencia_en_false()
    {
        using var factory = new TestAppFactory(profile: null, profileProvided: true);
        using var client = factory.CreateClient();

        var health = await GetHealthAsync(client);

        Assert.Equal("ok", health.Status);
        Assert.NotNull(health.Sources);
        Assert.NotNull(health.Evidence);
        Assert.False(health.Evidence!.Profile);
        Assert.False(health.Evidence.GitHub);
        Assert.False(health.Evidence.LinkedIn);
    }

    [Fact]
    public async Task Health_con_perfil_sin_snapshots_marca_solo_profile()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var health = await GetHealthAsync(client);

        Assert.NotNull(health.Evidence);
        Assert.True(health.Evidence!.Profile);
        Assert.False(health.Evidence.GitHub);
        Assert.False(health.Evidence.LinkedIn);
    }

    [Fact]
    public async Task Health_con_snapshots_marca_github_y_linkedin()
    {
        using var factory = new TestAppFactory(profile: Fakes.ProfileWithEvidence());
        using var client = factory.CreateClient();

        var health = await GetHealthAsync(client);

        Assert.NotNull(health.Evidence);
        Assert.True(health.Evidence!.Profile);
        Assert.True(health.Evidence.GitHub);
        Assert.True(health.Evidence.LinkedIn);
    }

    [Fact]
    public async Task Health_con_solo_github_no_marca_linkedin()
    {
        using var factory = new TestAppFactory(profile: Fakes.ProfileWithGitHubOnly());
        using var client = factory.CreateClient();

        var health = await GetHealthAsync(client);

        Assert.True(health.Evidence!.Profile);
        Assert.True(health.Evidence.GitHub);
        Assert.False(health.Evidence.LinkedIn);
    }

    [Fact]
    public async Task Health_mantiene_el_contrato_previo_de_status_y_sources()
    {
        using var factory = new TestAppFactory(withFailingSource: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        // Aditivo: las claves viejas siguen ahí y con el mismo tipo.
        Assert.Equal("ok", root.GetProperty("status").GetString());

        var sources = root.GetProperty("sources").EnumerateArray()
            .Select(s => s.GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
        Assert.Contains("RemotiveFake", sources);
        Assert.Contains("BrokenSource", sources);

        // Y aparece la evidencia nueva con sus tres flags. Sin snapshots (perfil por
        // defecto), pero con perfil: profile=true y el resto en false.
        var evidence = root.GetProperty("evidence");
        Assert.True(evidence.TryGetProperty("profile", out var profileFlag));
        Assert.True(evidence.TryGetProperty("github", out var githubFlag));
        Assert.True(evidence.TryGetProperty("linkedin", out var linkedinFlag));
        Assert.Equal(JsonValueKind.True, profileFlag.ValueKind);
        Assert.Equal(JsonValueKind.False, githubFlag.ValueKind);
        Assert.Equal(JsonValueKind.False, linkedinFlag.ValueKind);
    }

    [Fact]
    public async Task Health_sobrevive_a_un_proveedor_de_perfil_que_falla_sin_filtrar_rutas()
    {
        using var factory = new TestAppFactory(withBrokenProfile: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();

        // Ni la ruta interna ni el mensaje del proveedor se filtran por la salud.
        Assert.DoesNotContain("/ruta/interna", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("profile.json", body, StringComparison.OrdinalIgnoreCase);

        var health = JsonSerializer.Deserialize<JobHunterEndpoints.HealthResponse>(body, Json);
        Assert.Equal("ok", health!.Status);
        Assert.False(health.Evidence!.Profile);
        Assert.False(health.Evidence.GitHub);
        Assert.False(health.Evidence.LinkedIn);
    }

    /* ----------------------------------------------------------- /api/profile */

    [Fact]
    public async Task Profile_serializa_github_y_linkedin_en_camelCase()
    {
        using var factory = new TestAppFactory(profile: Fakes.ProfileWithEvidence());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        var github = root.GetProperty("github");
        Assert.Equal("roquerivas", github.GetProperty("login").GetString());
        Assert.Equal("https://github.com/roquerivas", github.GetProperty("url").GetString());
        Assert.True(github.TryGetProperty("fetchedAt", out _));
        Assert.True(github.TryGetProperty("languages", out var languages));
        Assert.Equal(70, languages.GetProperty("C#").GetInt32());

        var repositories = github.GetProperty("repositories");
        Assert.Equal(JsonValueKind.Array, repositories.ValueKind);
        var first = repositories[0];
        Assert.Equal("jobhunter", first.GetProperty("name").GetString());
        Assert.Equal(128, first.GetProperty("stars").GetInt32());
        Assert.False(first.GetProperty("isFork").GetBoolean());
        Assert.True(first.TryGetProperty("pushedAt", out _));

        var linkedin = root.GetProperty("linkedin");
        Assert.Equal("https://www.linkedin.com/in/roquerivas", linkedin.GetProperty("url").GetString());
        Assert.Equal("Full Stack .NET + React · remoto", linkedin.GetProperty("headline").GetString());
        Assert.Contains("React", linkedin.GetProperty("skills").EnumerateArray().Select(s => s.GetString()));
        Assert.True(linkedin.TryGetProperty("updatedAt", out _));

        // PascalCase no debe aparecer: la UI lee camelCase.
        Assert.False(root.TryGetProperty("GitHub", out _));
        Assert.False(root.TryGetProperty("LinkedIn", out _));
    }

    [Fact]
    public async Task Profile_sin_snapshots_no_inventa_las_claves()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var body = await client.GetStringAsync("/api/profile");
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        // Sin snapshot, la API omite la propiedad (WhenWritingNull) en lugar de mandar nulls.
        Assert.False(root.TryGetProperty("github", out _));
        Assert.False(root.TryGetProperty("linkedin", out _));
        Assert.Equal("Roque J. Rivas", root.GetProperty("name").GetString());
    }

    /* -------------------------------------------------------------- utilidades */

    private static async Task<JobHunterEndpoints.HealthResponse> GetHealthAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<JobHunterEndpoints.HealthResponse>(Json);
        Assert.NotNull(payload);
        return payload!;
    }
}
