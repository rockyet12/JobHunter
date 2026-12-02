using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Web.Composition;
using JobHunter.Web.Storage;

namespace JobHunter.Web.Endpoints;

/// <summary>
/// Endpoints de reporte + descarga SEGURA de los archivos generados.
/// </summary>
public static class ReportEndpoints
{
    /// <summary>Pedido del body de <c>POST /api/report</c>.</summary>
    public sealed record ReportRequest(string? Format, int? MinScore, int? MaxResults);

    /// <summary>Respuesta de <c>/api/report</c>: ruta relativa al repo + URL absoluta de descarga.</summary>
    public sealed record ReportResponse(string File, string Url);

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").WithTags("JobHunter");

        // GET /api/report?format=md|html|json&minScore=&maxResults=
        api.MapGet("/report", async (
                string? format,
                int? minScore,
                int? maxResults,
                SearchRunnerFactory runnerFactory,
                IEnumerable<IReportWriter> writers,
                ReportStorage storage,
                IProfileProvider profiles,
                HttpRequest request,
                SearchBudget budget,
                CancellationToken ct) =>
            {
                return await GenerateAsync(
                    format, minScore, maxResults,
                    runnerFactory, writers, storage, profiles, request, budget, ct);
            })
            .WithName("GetReport")
            .WithSummary("Genera un reporte en el formato pedido y devuelve la URL de descarga.");

        // POST /api/report con { format?, minScore?, maxResults? }
        api.MapPost("/report", async (
                ReportRequest? body,
                SearchRunnerFactory runnerFactory,
                IEnumerable<IReportWriter> writers,
                ReportStorage storage,
                IProfileProvider profiles,
                HttpRequest request,
                SearchBudget budget,
                CancellationToken ct) =>
            {
                return await GenerateAsync(
                    body?.Format, body?.MinScore, body?.MaxResults,
                    runnerFactory, writers, storage, profiles, request, budget, ct);
            })
            .WithName("CreateReport")
            .WithSummary("Igual que GET /api/report, con los parámetros en el cuerpo.");

        // GET /reports/{fileName} — descarga endurecida.
        app.MapGet("/reports/{fileName}", (string fileName, ReportStorage storage) =>
            {
                if (!storage.TryResolveDownload(fileName, out var fullPath, out var contentType))
                {
                    // Mismo 404 para "no existe", "nombre inválido" y "path traversal":
                    // no filtramos si un archivo fuera del directorio existe o no.
                    return Results.NotFound(new { error = "Reporte no encontrado." });
                }

                var stream = new FileStream(
                    fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

                return Results.File(stream, contentType, fileName, enableRangeProcessing: false);
            })
            .WithName("DownloadReport")
            .WithSummary("Descarga un reporte generado. Sólo archivos existentes dentro de data/reports.")
            .WithTags("JobHunter");

        return app;
    }

    private static async Task<IResult> GenerateAsync(
        string? format,
        int? minScore,
        int? maxResults,
        SearchRunnerFactory runnerFactory,
        IEnumerable<IReportWriter> writers,
        ReportStorage storage,
        IProfileProvider profiles,
        HttpRequest request,
        SearchBudget budget,
        CancellationToken ct)
    {
        var extension = ReportStorage.NormalizeExtension(format);
        if (extension is null)
        {
            return Results.Problem(
                title: "Formato de reporte inválido",
                detail: $"'{format}' no es un formato soportado. Usá md, html o json.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var resolvedMinScore = Math.Clamp(minScore ?? runnerFactory.Defaults.MinScore, 0, 100);
        var resolvedMaxResults = Math.Clamp(maxResults ?? runnerFactory.Defaults.MaxResults, 1, 500);

        // Perfil primero: un reporte sin perfil no tiene sentido y el 409 es más claro que un 500.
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
                detail: "No se puede generar un reporte sin perfil. Generalo con tools/profile.mjs " +
                        "o colocá data/profile.json y reintentá.",
                statusCode: StatusCodes.Status409Conflict);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(budget.Timeout);

        SearchReport report;
        try
        {
            report = await runnerFactory.GetOrRunAsync(resolvedMinScore, resolvedMaxResults, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Problem(
                title: "La búsqueda tardó demasiado",
                detail: $"Se superó el límite de {budget.Seconds}s al preparar el reporte.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }

        // Writer: el de infraestructura para esa extensión; si no hay, el local equivalente.
        var writer = writers.FirstOrDefault(w =>
                         string.Equals(w.Extension.TrimStart('.'), extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
                     ?? LocalReportWriters.For(extension);

        if (writer is null)
        {
            return Results.Problem(
                title: "Sin escritor de reportes",
                detail: $"No hay IReportWriter disponible para '{extension}'.",
                statusCode: StatusCodes.Status501NotImplemented);
        }

        string fileName;
        try
        {
            fileName = await storage.SaveAsync(report, extension, writer, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Problem(
                title: "El reporte tardó demasiado en escribirse",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception ex)
        {
            return Results.Problem(
                title: "No se pudo escribir el reporte",
                detail: ex.Message,
                statusCode: StatusCodes.Status500InternalServerError);
        }

        return Results.Ok(BuildResponse(storage, request, fileName));
    }

    private static ReportResponse BuildResponse(ReportStorage storage, HttpRequest request, string fileName)
    {
        var relativePath = RepoLocations.ToRepoRelativePath(Path.Combine(storage.ReportsDirectory, fileName));
        return new ReportResponse(relativePath, ReportStorage.BuildDownloadUrl(request, fileName));
    }
}
