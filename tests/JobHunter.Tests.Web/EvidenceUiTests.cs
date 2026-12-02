using System.Net;
using System.Text.RegularExpressions;
using JobHunter.Tests.Web.Support;

namespace JobHunter.Tests.Web;

/// <summary>
/// Reglas de la UI que no dependen de un navegador: anti-XSS, enlaces externos seguros,
/// marcado de la evidencia externa y garantías del CSS.
/// Sin red: todo se lee de los estáticos servidos por el host de test.
/// </summary>
public sealed class EvidenceUiTests
{
    /* ------------------------------------------------------------ anti-XSS */

    [Fact]
    public async Task Ningun_estatico_usa_sumideros_de_html_crudo()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Regla del proyecto: DOM sólo con createElement + textContent.
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("outerHTML", js);
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.DoesNotContain("document.write", js);
        Assert.DoesNotContain("eval(", js);
        Assert.DoesNotContain("new Function", js);
        Assert.DoesNotContain("createContextualFragment", js);
        Assert.DoesNotContain("srcdoc", js);
    }

    [Fact]
    public async Task Todo_enlace_externo_abre_con_noopener_noreferrer()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Regla: cada target="_blank" se acompaña de rel="noopener noreferrer".
        // Todo rel="noopener noreferrer" es correcto, pero no al revés: un enlace sin
        // target="_blank" (la descarga del reporte) también puede llevar rel.
        var blanks = Regex.Matches(js, "\"target\"\\s*,\\s*\"_blank\"").Count;
        var safeRels = Regex.Matches(js, "\"rel\"\\s*,\\s*\"noopener noreferrer\"").Count;

        Assert.True(blanks > 0, "app.js debería abrir enlaces externos en pestaña nueva.");
        Assert.True(
            safeRels >= blanks,
            $"Hay {blanks} target=_blank y sólo {safeRels} rel=\"noopener noreferrer\".");

        // Cada bloque de target debe tener su rel en la línea siguiente.
        foreach (Match match in Regex.Matches(js, "\"target\"\\s*,\\s*\"_blank\""))
        {
            var window = js.Substring(match.Index, Math.Min(160, js.Length - match.Index));
            Assert.Contains("noopener noreferrer", window);
        }

        // Y las URLs de terceros pasan por el validador http(s).
        Assert.Contains("function safeUrl", js);
        Assert.Contains("parsed.protocol === \"http:\"", js);
    }

    /* --------------------------------------------------------- evidencia UI */

    [Fact]
    public async Task El_js_consume_github_y_linkedin_en_camelCase()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Mismas claves que serializa /api/profile.
        Assert.Contains("profile.github", js);
        Assert.Contains("profile.linkedin", js);
        Assert.Contains("snapshot.repositories", js);
        Assert.Contains("snapshot.languages", js);
        Assert.Contains("repo.stars", js);
        Assert.Contains("repo.name", js);
        Assert.Contains("snapshot.headline", js);
        Assert.Contains("snapshot.skills", js);
        Assert.Contains("snapshot.url", js);
    }

    [Fact]
    public async Task La_evidencia_no_tiene_placeholders_inventados()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Sin snapshot no se dibuja la sección: los builders devuelven null.
        Assert.Contains("if (!snapshot || typeof snapshot !== \"object\") return null;", js);
        Assert.Contains("return wrap.childNodes.length ? wrap : null;", js);

        // Nada de textos de relleno tipo "sin datos" dentro de las tarjetas de evidencia.
        Assert.DoesNotContain("Sin datos de GitHub", js);
        Assert.DoesNotContain("Sin datos de LinkedIn", js);
        Assert.DoesNotContain("Sin repositorios", js);
        Assert.DoesNotContain("datos inventados por defecto", js);
    }

    [Fact]
    public async Task El_js_tolera_un_health_sin_evidencia()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var js = await client.GetStringAsync("/js/app.js");

        // Compatibilidad con una API vieja: sin flags se muestra "—", nunca un dato falso.
        Assert.Contains("function renderEvidenceStat", js);
        Assert.Contains("if (!evidence || typeof evidence !== \"object\")", js);
        Assert.Contains("evidence.github === true", js);
        Assert.Contains("evidence.linkedin === true", js);
    }

    [Fact]
    public async Task El_html_expone_el_indicador_de_evidencia_y_las_secciones_siguen()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");

        Assert.Contains("id=\"stat-evidence\"", html);
        // Etiqueta corta a propósito: el panel del hero es angosto.
        Assert.Contains("<dt>Evidencia</dt>", html);
        // El indicador arranca sin valor: lo llena /api/health, no el HTML.
        Assert.Contains("id=\"stat-evidence\">—<", html);

        // Ningún bloque de evidencia queda fijo en el HTML: lo construye el JS.
        Assert.DoesNotContain("evidence--github", html);
        Assert.DoesNotContain("evidence--linkedin", html);
    }

    /* ---------------------------------------------------------------- CSS */

    [Fact]
    public async Task El_css_cubre_la_evidencia_y_sus_garantias()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/css/app.css");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var css = await response.Content.ReadAsStringAsync();

        // Componentes nuevos, con el vocabulario BEM-ish del proyecto.
        Assert.Contains(".profile__evidence", css);
        Assert.Contains(".evidence__head", css);
        Assert.Contains(".lang__fill", css);
        Assert.Contains(".repo__name", css);

        // Responsive: 2 columnas desde tablet, 1 en 320px, acotado en ultrawide.
        Assert.Contains("@media (min-width: 48rem)", css);
        Assert.Contains("@media (max-width: 30rem)", css);
        Assert.Contains("@media (min-width: 120rem)", css);
        Assert.Contains("min-width: 120rem", css);

        // Garantías que la suite ya exigía y no deben perderse.
        Assert.Contains("prefers-reduced-motion", css);
        Assert.Contains("prefers-contrast", css);
        Assert.Contains(":focus-visible", css);
        Assert.Contains("clamp(", css);
        Assert.Contains("max-width: 30rem", css);
        Assert.Contains("orientation: landscape", css);

        // La animación de las barras de lenguaje se apaga con reduced-motion.
        var reduced = css.IndexOf("@media (prefers-reduced-motion: reduce)", StringComparison.Ordinal);
        Assert.True(reduced >= 0);
        Assert.Contains(".lang__fill { animation: none; }", css[reduced..]);
    }

    [Fact]
    public async Task La_evidencia_no_depende_de_animacion_para_verse()
    {
        using var factory = new TestAppFactory();
        using var client = factory.CreateClient();

        var css = await client.GetStringAsync("/css/app.css");

        // Sin opacidad inicial: si el navegador no anima, el contenido igual se lee.
        var evidenceBlock = ExtractRule(css, ".evidence {");
        Assert.NotNull(evidenceBlock);
        Assert.DoesNotContain("opacity: 0", evidenceBlock!);

        // Los repositorios conservan contraste: usan tokens de texto, no grises sueltos.
        Assert.Contains("color: var(--text-faint);", css);
    }

    /// <summary>Devuelve el cuerpo de la primera regla que empieza con <paramref name="selector"/>.</summary>
    private static string? ExtractRule(string css, string selector)
    {
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        if (start < 0) return null;

        var open = css.IndexOf('{', start);
        var close = css.IndexOf('}', open);
        if (open < 0 || close < 0) return null;

        return css[open..close];
    }
}
