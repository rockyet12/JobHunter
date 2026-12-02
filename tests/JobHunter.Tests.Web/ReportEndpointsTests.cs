using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobHunter.Tests.Web.Support;
using JobHunter.Web.Endpoints;
using JobHunter.Web.Storage;

namespace JobHunter.Tests.Web;

/// <summary>
/// Reportes: generación en los tres formatos, metadatos de la respuesta, descarga real
/// y la batería de casos de path traversal.
/// </summary>
public sealed class ReportEndpointsTests
{
    // La API serializa enums como strings: el cliente de test debe leerlos igual.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData("md")]
    [InlineData("html")]
    [InlineData("json")]
    public async Task Report_get_escribe_el_archivo_y_devuelve_url(string format)
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/report?format={format}&minScore=45&maxResults=40");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);
        Assert.NotNull(payload);

        // `file` es ruta relativa al repo con separadores '/'.
        Assert.False(string.IsNullOrWhiteSpace(payload!.File));
        Assert.DoesNotContain('\\', payload.File);
        Assert.EndsWith($".{format}", payload.File, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"reports/", payload.File, StringComparison.OrdinalIgnoreCase);

        // `url` es absoluta y apunta a /reports/{fileName}.
        var url = new Uri(payload.Url);
        Assert.Equal("http", url.Scheme);
        Assert.StartsWith("/reports/", url.AbsolutePath, StringComparison.Ordinal);

        // El archivo existe en disco, dentro del directorio de reportes.
        var fileName = Path.GetFileName(url.AbsolutePath);
        var onDisk = Path.Combine(factory.ReportsDirectory, fileName);
        Assert.True(File.Exists(onDisk), $"No se creó {onDisk}");
        Assert.True(new FileInfo(onDisk).Length > 0, "El reporte quedó vacío.");
    }

    [Fact]
    public async Task Report_post_usa_el_body_y_devuelve_file_y_url()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/report", new { format = "md", minScore = 60, maxResults = 10 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);
        Assert.NotNull(payload);
        Assert.StartsWith("reports/", payload!.File.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/reports/", payload.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_post_sin_body_usa_valores_por_defecto()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/report", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);
        Assert.EndsWith(".md", payload!.File, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Report_el_nombre_incluye_timestamp_utc()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/report?format=json");
        var payload = await response.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);

        var fileName = Path.GetFileName(new Uri(payload!.Url).AbsolutePath);
        Assert.Matches(@"^jobhunter-\d{8}-\d{6}Z-[0-9a-f]{6}\.json$", fileName);
    }

    [Fact]
    public async Task Report_formato_invalido_devuelve_400()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/report?format=pdf");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("md", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Report_sin_perfil_devuelve_409()
    {
        using var factory = new TestAppFactory(profile: null, profileProvided: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/report?format=md");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task La_url_devuelta_descarga_el_contenido_real()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var created = await client.GetAsync("/api/report?format=md");
        var payload = await created.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);

        using var download = await client.GetAsync(new Uri(payload!.Url).PathAndQuery);

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("text/markdown", download.Content.Headers.ContentType?.MediaType);

        var text = await download.Content.ReadAsStringAsync();
        Assert.Contains("Roque J. Rivas", text);
    }

    [Fact]
    public async Task Descarga_html_e_json_tienen_el_content_type_correcto()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        foreach (var (format, mediaType) in new[] { ("html", "text/html"), ("json", "application/json") })
        {
            using var created = await client.GetAsync($"/api/report?format={format}");
            var payload = await created.Content.ReadFromJsonAsync<ReportEndpoints.ReportResponse>(Json);

            using var download = await client.GetAsync(new Uri(payload!.Url).PathAndQuery);

            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(mediaType, download.Content.Headers.ContentType?.MediaType);
        }
    }

    [Theory]
    // Traversal clásico y variantes con/sin encoding
    [InlineData("/reports/../../appsettings.json")]
    [InlineData("/reports/..%2F..%2Fappsettings.json")]
    [InlineData("/reports/%2e%2e%2f%2e%2e%2fappsettings.json")]
    [InlineData("/reports/..\\..\\appsettings.json")]
    [InlineData("/reports/....//appsettings.json")]
    [InlineData("/reports/subdir/archivo.md")]
    [InlineData("/reports/subdir%2Farchivo.md")]
    // Archivos fuera del directorio de reportes
    [InlineData("/reports/jobs.db")]
    [InlineData("/reports/profile.json")]
    [InlineData("/reports/appsettings.json")]
    // Extensión no permitida / inexistente
    [InlineData("/reports/reporte.exe")]
    [InlineData("/reports/reporte.cs")]
    [InlineData("/reports/no-existe.md")]
    [InlineData("/reports/jobhunter-20250101-000000Z-abcdef.txt")]
    public async Task Reports_rechaza_path_traversal_y_archivos_fuera_del_directorio(string path)
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        // Sembramos archivos "sensibles" fuera del directorio de reportes para probar contención.
        await File.WriteAllTextAsync(Path.Combine(factory.DataDirectory, "profile.json"), """{"name":"secreto"}""");
        await File.WriteAllTextAsync(Path.Combine(factory.DataDirectory, "jobs.db"), "no-es-un-reporte");

        using var response = await client.GetAsync(path);

        Assert.True(
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest
                or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden,
            $"'{path}' devolvió {(int)response.StatusCode}, se esperaba 400/403/404/405.");

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secreto", body);
    }

    [Fact]
    public async Task Reports_rechaza_traversal_a_un_archivo_que_si_existe_fuera()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        // Archivo real y sensible justo al lado (un nivel arriba) de data/reports.
        var outside = Path.Combine(factory.DataDirectory, "secreto-real.md");
        await File.WriteAllTextAsync(outside, "CONTENIDO SECRETO");
        Assert.True(File.Exists(outside));

        using var response = await client.GetAsync("/reports/../secreto-real.md");

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("CONTENIDO SECRETO", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reports_sirve_un_archivo_valido_creado_por_el_endpoint()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        // Nombre y contenido sembrados a mano, con nombre válido, para probar el camino feliz aislado.
        var fileName = "jobhunter-20250501-120000Z-abc123.md";
        await File.WriteAllTextAsync(Path.Combine(factory.ReportsDirectory, fileName), "# Reporte\n\nContenido.", Encoding.UTF8);

        using var response = await client.GetAsync($"/reports/{fileName}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Contenido.", await response.Content.ReadAsStringAsync());
    }

    // ------------------------------------------------- resolución de nombres

    [Theory]
    [InlineData("reporte.md", true)]
    [InlineData("jobhunter-20250501-120000Z-abc123.html", true)]
    [InlineData("../reporte.md", false)]
    [InlineData("..\\reporte.md", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("sub/reporte.md", false)]
    [InlineData("reporte.exe", false)]
    [InlineData("reporte", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("reporte.md.tmp", false)]
    [InlineData(".hidden.md", false)]
    public void ReportStorage_valida_nombres_de_archivo(string requested, bool shouldResolve)
    {
        var dir = Path.Combine(Path.GetTempPath(), "jobhunter-reportstorage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var storage = new ReportStorage(dir);

            // Todos los nombres plausibles existen en disco: así probamos la validación del nombre,
            // no la existencia.
            var baseName = Path.GetFileName(requested.Replace('\\', '/'));
            if (!string.IsNullOrWhiteSpace(baseName) && !baseName.Contains("..", StringComparison.Ordinal))
                File.WriteAllText(Path.Combine(dir, baseName), "x");

            var resolved = storage.TryResolveDownload(requested, out var fullPath, out var contentType);

            if (shouldResolve)
            {
                Assert.True(resolved);
                Assert.True(File.Exists(fullPath));
                Assert.StartsWith("text/", contentType, StringComparison.Ordinal);
            }
            else
            {
                Assert.False(resolved);
                Assert.Empty(fullPath);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReportStorage_contiene_los_paths_canonicos()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jobhunter-reportstorage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var storage = new ReportStorage(dir);

            Assert.True(storage.IsInsideReportsDirectory(Path.Combine(storage.ReportsDirectory, "a.md")));
            Assert.False(storage.IsInsideReportsDirectory(storage.ReportsDirectory));
            Assert.False(storage.IsInsideReportsDirectory(Path.Combine(storage.ReportsDirectory, "..", "a.md")));
            Assert.False(storage.IsInsideReportsDirectory("/etc/passwd"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("md", ".md")]
    [InlineData("MD", ".md")]
    [InlineData("markdown", ".md")]
    [InlineData("html", ".html")]
    [InlineData("htm", ".html")]
    [InlineData("json", ".json")]
    [InlineData(".md", ".md")]
    [InlineData(null, ".md")]
    [InlineData("pdf", null)]
    [InlineData("exe", null)]
    public void NormalizeExtension_acepta_solo_los_formatos_soportados(string? format, string? expected)
    {
        Assert.Equal(expected, ReportStorage.NormalizeExtension(format));
    }
}
