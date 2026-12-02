using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Tests.Web.Support;
using JobHunter.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace JobHunter.Tests.Web;

/// <summary>Contrato de endpoints de la API: rutas, códigos y forma de las respuestas.</summary>
public sealed class ApiEndpointsTests
{
    // La API serializa enums como strings: el cliente de test debe leerlos igual.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Health_devuelve_ok_y_las_fuentes_registradas()
    {
        using var factory = new TestAppFactory(withFailingSource: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<JobHunterEndpoints.HealthResponse>(Json);
        Assert.NotNull(payload);
        Assert.Equal("ok", payload!.Status);
        Assert.Contains("RemotiveFake", payload.Sources);
        Assert.Contains("BrokenSource", payload.Sources);
        Assert.Equal(payload.Sources.Length, payload.Sources.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Profile_devuelve_el_perfil_del_proveedor()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/profile");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var profile = await response.Content.ReadFromJsonAsync<CandidateProfile>(Json);
        Assert.NotNull(profile);
        Assert.Equal("Roque J. Rivas", profile!.Name);
        Assert.Equal(-180, profile.UtcOffsetMinutes);
        Assert.NotEmpty(profile.SkillGroups);
    }

    [Fact]
    public async Task Profile_sin_perfil_devuelve_404_con_mensaje_claro()
    {
        using var factory = new TestAppFactory(profile: null, profileProvided: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/profile");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("perfil", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile.mjs", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Search_devuelve_reporte_puntuado()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/search?minScore=45&maxResults=40");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var report = await response.Content.ReadFromJsonAsync<SearchReport>(Json);
        Assert.NotNull(report);
        Assert.Equal("Roque J. Rivas", report!.Profile.Name);
        Assert.NotEmpty(report.Jobs);
        Assert.NotEmpty(report.Sources);
        // Enums legibles en el JSON para que la UI no dependa de números.
        Assert.All(report.Jobs, job => Assert.Equal(FitVerdict.StrongFit, job.Score.Verdict));
    }

    [Fact]
    public async Task Search_sin_perfil_devuelve_409()
    {
        using var factory = new TestAppFactory(profile: null, profileProvided: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/search");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("perfil", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Search_reporta_las_fuentes_que_fallaron()
    {
        using var factory = new TestAppFactory(withFailingSource: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/search");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var report = await response.Content.ReadFromJsonAsync<SearchReport>(Json);
        var broken = Assert.Single(report!.Sources, s => !s.Ok);
        Assert.Equal("BrokenSource", broken.Source);
        Assert.False(string.IsNullOrWhiteSpace(broken.Error));
    }

    [Fact]
    public async Task Search_sin_resultados_devuelve_lista_vacia_no_null()
    {
        using var factory = new TestAppFactory(jobs: () => []);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/search");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<SearchReport>(Json);
        Assert.NotNull(report);
        Assert.Empty(report!.Jobs);
        Assert.Equal(0, report.EligibleCount);
    }

    [Fact]
    public async Task Jobs_devuelve_los_avisos_del_almacen()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/jobs?limit=50");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var jobs = await response.Content.ReadFromJsonAsync<List<JobPosting>>(Json);
        Assert.NotNull(jobs);
        Assert.Equal(3, jobs!.Count);
        Assert.All(jobs, job => Assert.False(string.IsNullOrWhiteSpace(job.Url)));
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("-40", 1)]
    [InlineData("2", 2)]
    [InlineData("9999", 3)]
    public async Task Jobs_acota_el_limite_entre_1_y_500(string requested, int expected)
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/jobs?limit={requested}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var jobs = await response.Content.ReadFromJsonAsync<List<JobPosting>>(Json);
        Assert.Equal(expected, jobs!.Count);
    }

    [Fact]
    public async Task Jobs_sin_limite_usa_50_por_defecto()
    {
        var many = Enumerable.Range(1, 80).Select(i => Fakes.Job($"job-{i}")).ToArray();
        using var factory = new TestAppFactory(jobs: () => many);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var jobs = await response.Content.ReadFromJsonAsync<List<JobPosting>>(Json);
        Assert.Equal(50, jobs!.Count);
    }

    [Fact]
    public async Task Arranque_sobrevive_a_un_almacen_que_falla_y_jobs_devuelve_503()
    {
        using var factory = new TestAppFactory(withBrokenStore: true);
        using var client = factory.CreateClient();

        // El host levantó igual: la salud responde.
        using var health = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var response = await client.GetAsync("/api/jobs");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("sqlite bloqueado", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OpenApi_se_expone_en_openapi_v1_json()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"openapi\"", document);
        Assert.Contains("/api/health", document);
    }

    [Fact]
    public async Task El_host_de_test_usa_solo_fuentes_fake()
    {
        using var factory = new TestAppFactory(withFailingSource: true);
        var sources = factory.Services.GetServices<IJobSource>().ToList();

        Assert.Equal(2, sources.Count);
        Assert.All(sources, source =>
            Assert.True(
                source is FakeJobSource or FailingJobSource,
                $"Fuente inesperada en el host de test: {source.GetType().FullName}"));
    }
}
