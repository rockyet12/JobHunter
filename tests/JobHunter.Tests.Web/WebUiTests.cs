using System.Net;
using JobHunter.Tests.Web.Support;
using JobHunter.Web.Storage;

namespace JobHunter.Tests.Web;

/// <summary>
/// UI estática: se sirve desde wwwroot, tiene las secciones esperadas y no introduce
/// patrones peligrosos (innerHTML con datos de la API).
/// </summary>
public sealed class WebUiTests
{
    [Fact]
    public async Task La_raiz_sirve_el_html_de_la_app()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lang=\"es\"", html);
        Assert.Contains("JobHunter", html);
        Assert.Contains("Roque J. Rivas", html);
        Assert.Contains("100% remoto", html);
    }

    [Fact]
    public async Task El_html_incluye_las_cinco_secciones_y_accesibilidad_basica()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");

        // Secciones del producto
        Assert.Contains("id=\"hero\"", html);
        Assert.Contains("id=\"buscar\"", html);
        Assert.Contains("id=\"resultados\"", html);
        Assert.Contains("id=\"perfil\"", html);
        Assert.Contains("id=\"reporte\"", html);

        // Accesibilidad
        Assert.Contains("skip-link", html);
        Assert.Contains("aria-live=\"polite\"", html);
        Assert.Contains("<label for=\"min-score\"", html);
        Assert.Contains("<label for=\"max-results\"", html);
        Assert.Contains("aria-busy", html);
    }

    [Fact]
    public async Task El_css_y_el_js_se_sirven_y_el_css_tiene_lo_esencial()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var css = await client.GetAsync("/css/app.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);

        var cssText = await css.Content.ReadAsStringAsync();
        Assert.Contains("prefers-reduced-motion", cssText);
        Assert.Contains("prefers-contrast", cssText);
        Assert.Contains(":focus-visible", cssText);
        Assert.Contains("clamp(", cssText);
        Assert.Contains("min-width: 120rem", cssText);       // ultrawide
        Assert.Contains("max-width: 30rem", cssText);        // ~320px
        Assert.Contains("orientation: landscape", cssText);  // landscape

        using var js = await client.GetAsync("/js/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);

        var jsText = await js.Content.ReadAsStringAsync();
        Assert.Contains("IntersectionObserver", jsText);
        Assert.Contains("textContent", jsText);
        Assert.Contains("rel", jsText);
        Assert.Contains("noopener", jsText);
    }

    [Fact]
    public async Task El_js_no_usa_innerHTML_ni_document_write()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Regla anti-XSS del proyecto: el DOM se construye con createElement/textContent.
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("outerHTML", js);
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.DoesNotContain("document.write", js);
        Assert.DoesNotContain("eval(", js);
    }

    [Fact]
    public async Task El_favicon_y_el_404_de_estaticos_no_rompen()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var icon = await client.GetAsync("/favicon.svg");
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);

        using var missing = await client.GetAsync("/no-existe-esta-pagina");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public void RepoLocations_respeta_la_variable_de_entorno()
    {
        var previous = Environment.GetEnvironmentVariable(RepoLocations.DataDirEnvVar);
        var temp = Path.Combine(Path.GetTempPath(), "jobhunter-locations-" + Guid.NewGuid().ToString("N"));

        try
        {
            Environment.SetEnvironmentVariable(RepoLocations.DataDirEnvVar, temp);

            Assert.Equal(Path.GetFullPath(temp), RepoLocations.ResolveDataDirectory());
            Assert.Equal(Path.Combine(Path.GetFullPath(temp), "reports"), RepoLocations.ResolveReportsDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable(RepoLocations.DataDirEnvVar, previous);
        }
    }

    [Fact]
    public void RepoRelativePath_usa_separadores_unix_y_queda_dentro_del_repo()
    {
        var relative = RepoLocations.ToRepoRelativePath(
            Path.Combine(RepoLocations.ResolveReportsDirectory(), "jobhunter-x.md"));

        Assert.DoesNotContain('\\', relative);
        Assert.EndsWith("jobhunter-x.md", relative, StringComparison.Ordinal);
        Assert.False(relative.StartsWith("..", StringComparison.Ordinal));
    }
}
