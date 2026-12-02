using System.Text.Json.Serialization;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Web.Composition;
using JobHunter.Web.Storage;

namespace JobHunter.Web.Endpoints;

/// <summary>
/// Módulo de endpoints de JobHunter. Todo lo que expone la API se mapea desde acá.
/// </summary>
public static class JobHunterEndpoints
{
    public const int DefaultMinScore = 45;
    public const int DefaultMaxResults = 40;

    public static IEndpointRouteBuilder MapJobHunterEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapApiEndpoints();
        app.MapReportEndpoints();
        return app;
    }

    private static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").WithTags("JobHunter");

        // GET /api/health → { status, sources[], evidence: { profile, github, linkedin } }
        api.MapGet("/health", async (IEnumerable<IJobSource> sources, IProfileProvider profiles, CancellationToken ct) =>
            {
                var names = sources
                    .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name))
                    .Select(s => s.Name!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToArray();

                // Un perfil legible puede ser costoso (lee un JSON, quizá con red detrás):
                // si falla, la salud sigue respondiendo "sin evidencia" en vez de caerse.
                CandidateProfile? profile = null;
                try
                {
                    profile = await profiles.LoadAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
                }
                catch (Exception)
                {
                    // Sin datos sensibles ni rutas internas: la salud sigue en "ok" con
                    // evidencia en false, porque la API está viva aunque el perfil no.
                    return Results.Ok(new HealthResponse("ok", names, HealthEvidence.None));
                }

                var evidence = new HealthEvidence(
                    Profile: profile is not null,
                    GitHub: profile?.GitHub is not null,
                    LinkedIn: profile?.LinkedIn is not null);

                return Results.Ok(new HealthResponse("ok", names, evidence));
            })
            .WithName("GetHealth")
            .WithSummary("Estado del servicio, fuentes registradas y evidencia externa disponible.");

        // GET /api/profile → CandidateProfile | 404
        api.MapGet("/profile", async (IProfileProvider profiles, CancellationToken ct) =>
            {
                CandidateProfile? profile;
                try
                {
                    profile = await profiles.LoadAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
                }
                catch (Exception ex)
                {
                    return Results.Problem(
                        title: "No se pudo leer el perfil",
                        detail: ex.Message,
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                if (profile is null)
                {
                    return Results.Problem(
                        title: "No hay perfil de candidato",
                        detail: "Todavía no existe un perfil. Generalo con tools/profile.mjs " +
                                "o colocá data/profile.json y volvé a intentar.",
                        statusCode: StatusCodes.Status404NotFound);
                }

                return Results.Ok(profile);
            })
            .WithName("GetProfile")
            .WithSummary("Perfil del candidato usado para puntuar las búsquedas.");

        // GET /api/search?minScore=45&maxResults=40 → SearchReport | 409 sin perfil | 504 timeout
        api.MapGet("/search", async (
                int? minScore,
                int? maxResults,
                SearchRunnerFactory runnerFactory,
                IProfileProvider profiles,
                SearchBudget budget,
                CancellationToken ct) =>
            {
                var resolvedMinScore = Math.Clamp(minScore ?? runnerFactory.Defaults.MinScore, 0, 100);
                var resolvedMaxResults = Math.Clamp(maxResults ?? runnerFactory.Defaults.MaxResults, 1, 500);

                // Sin perfil no hay scoring posible: 409 con mensaje claro en vez de un error opaco.
                CandidateProfile? profile;
                try
                {
                    profile = await profiles.LoadAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Results.Problem(
                        title: "No se pudo leer el perfil",
                        detail: ex.Message,
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                if (profile is null)
                {
                    return Results.Problem(
                        title: "Falta el perfil del candidato",
                        detail: "No se puede puntuar sin perfil. Generalo con tools/profile.mjs " +
                                "o colocá data/profile.json y reintentá.",
                        statusCode: StatusCodes.Status409Conflict);
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(budget.Timeout);

                try
                {
                    var runner = runnerFactory.Create(resolvedMinScore, resolvedMaxResults);
                    var report = await runner.RunAsync(timeout.Token);
                    runnerFactory.Cache(report, resolvedMinScore, resolvedMaxResults);
                    return Results.Ok(report);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return Results.Problem(
                        title: "La búsqueda tardó demasiado",
                        detail: $"Se superó el límite de {budget.Seconds}s. " +
                                "Probá de nuevo o reducí la cantidad de fuentes activas.",
                        statusCode: StatusCodes.Status504GatewayTimeout);
                }
            })
            .WithName("SearchJobs")
            .WithSummary("Ejecuta la búsqueda, puntúa y devuelve el reporte en memoria.");

        // GET /api/jobs?limit=50 → JobPosting[]
        api.MapGet("/jobs", async (int? limit, IJobStore store, CancellationToken ct) =>
            {
                var resolvedLimit = Math.Clamp(limit ?? 50, 1, 500);

                if (StoreAvailability.Failure is { } failure)
                {
                    return Results.Problem(
                        title: "Almacén de empleos no disponible",
                        detail: failure,
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                try
                {
                    var jobs = await store.GetRecentAsync(resolvedLimit, ct);
                    return Results.Ok(jobs);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
                }
                catch (Exception ex)
                {
                    return Results.Problem(
                        title: "No se pudieron leer los empleos guardados",
                        detail: ex.Message,
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .WithName("GetRecentJobs")
            .WithSummary("Avisos guardados recientemente por el almacén, más nuevos primero.");

        return app;
    }

    /// <summary>
    /// Respuesta de <c>/api/health</c>. Aditiva: <c>status</c> y <c>sources</c> se mantienen
    /// tal cual y <c>evidence</c> informa qué evidencia externa hay disponible.
    /// </summary>
    public sealed record HealthResponse(string Status, string[] Sources, HealthEvidence? Evidence = null);

    /// <summary>
    /// Evidencia externa disponible en el perfil. Sólo booleanos: nunca rutas ni datos del perfil.
    /// </summary>
    public sealed record HealthEvidence(
        [property: JsonPropertyName("profile")] bool Profile,
        [property: JsonPropertyName("github")] bool GitHub,
        [property: JsonPropertyName("linkedin")] bool LinkedIn)
    {
        /// <summary>Sin perfil ni snapshots.</summary>
        public static HealthEvidence None { get; } = new(false, false, false);
    }
}
