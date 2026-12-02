using System.Globalization;
using System.Text.RegularExpressions;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Web.Storage;

/// <summary>
/// Persistencia de reportes en <c>data/reports</c> y resolución SEGURA de descargas.
///
/// Seguridad: el nombre de archivo que llega por HTTP nunca se concatena a una ruta sin validar.
/// Se acepta sólo un nombre simple (<c>^[A-Za-z0-9][A-Za-z0-9._-]{0,120}$</c>), sin separadores
/// ni <c>..</c>, con extensión permitida, existente en disco y cuyo path canónico quede
/// contenido en el directorio de reportes. Cualquier otra cosa es 404.
/// </summary>
public sealed partial class ReportStorage
{
    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".md", ".html", ".json" };

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = "text/markdown; charset=utf-8",
        [".html"] = "text/html; charset=utf-8",
        [".json"] = "application/json; charset=utf-8"
    };

    public ReportStorage(string reportsDirectory)
    {
        ReportsDirectory = Path.GetFullPath(reportsDirectory);
    }

    /// <summary>Directorio absoluto donde viven los reportes.</summary>
    public string ReportsDirectory { get; }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,120}$")]
    private static partial Regex SafeFileName();

    /// <summary>
    /// Escribe el reporte con el <see cref="IReportWriter"/> del formato pedido y devuelve
    /// el nombre de archivo generado (incluye timestamp UTC).
    /// </summary>
    public async Task<string> SaveAsync(SearchReport report, string format, IReportWriter writer, CancellationToken ct)
    {
        var extension = NormalizeExtension(format)
            ?? throw new ArgumentException($"Formato de reporte no soportado: '{format}'.", nameof(format));

        if (!string.Equals(writer.Extension.TrimStart('.'), extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"El writer resuelto escribe '{writer.Extension}' y se pidió '{extension}'.");

        Directory.CreateDirectory(ReportsDirectory);

        var fileName = BuildFileName(extension, report.GeneratedAt, ct.IsCancellationRequested);
        var fullPath = Path.Combine(ReportsDirectory, fileName);

        await using (var stream = new FileStream(
                         fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await writer.WriteAsync(report, stream, ct);
        }

        return fileName;
    }

    /// <summary>
    /// Resuelve de forma segura un nombre de archivo pedido por HTTP.
    /// Devuelve <c>false</c> (→ 404) ante traversal, nombre inválido, extensión no permitida
    /// o archivo inexistente.
    /// </summary>
    public bool TryResolveDownload(string? requestedName, out string fullPath, out string contentType)
    {
        fullPath = string.Empty;
        contentType = "application/octet-stream";

        if (string.IsNullOrWhiteSpace(requestedName))
            return false;

        var name = requestedName.Trim();

        // 1) sólo nombre simple: nada de "dir/archivo", "..\..\" ni separadores codificados.
        if (!string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal))
            return false;

        if (name.Contains("..", StringComparison.Ordinal))
            return false;

        // 2) charset whitelist + longitud acotada.
        if (!SafeFileName().IsMatch(name))
            return false;

        // 3) extensión permitida (nada de .cs, .db, .json del perfil, etc.).
        var extension = Path.GetExtension(name);
        if (!AllowedExtensions.Contains(extension))
            return false;

        // 4) debe existir dentro del directorio de reportes, con path canónico contenido.
        var candidate = Path.GetFullPath(Path.Combine(ReportsDirectory, name));
        if (!IsInsideReportsDirectory(candidate))
            return false;

        if (!File.Exists(candidate))
            return false;

        fullPath = candidate;
        contentType = ContentTypes.TryGetValue(extension, out var type) ? type : "application/octet-stream";
        return true;
    }

    /// <summary>
    /// Comprueba contención canónica bajo el directorio de reportes.
    /// El path del candidato se normaliza primero, así <c>reports/../x</c> nunca cuenta como contenido.
    /// </summary>
    public bool IsInsideReportsDirectory(string candidateFullPath)
    {
        if (string.IsNullOrWhiteSpace(candidateFullPath))
            return false;

        string canonicalCandidate;
        try
        {
            canonicalCandidate = Path.GetFullPath(candidateFullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var rootWithSeparator = ReportsDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? ReportsDirectory
            : ReportsDirectory + Path.DirectorySeparatorChar;

        return canonicalCandidate.StartsWith(rootWithSeparator, StringComparison.Ordinal)
               && canonicalCandidate.Length > rootWithSeparator.Length;
    }

    /// <summary>Extensión normalizada (".md", ".html", ".json") o <c>null</c> si no se soporta.</summary>
    public static string? NormalizeExtension(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return ".md";

        var normalized = format.Trim().TrimStart('.').ToLowerInvariant();
        return normalized switch
        {
            "md" or "markdown" => ".md",
            "html" or "htm" => ".html",
            "json" => ".json",
            _ => null
        };
    }

    /// <summary>URL de descarga relativa al host: <c>/reports/{fileName}</c>.</summary>
    public static string BuildDownloadUrl(HttpRequest request, string fileName) =>
        $"{request.Scheme}://{request.Host}{request.PathBase}/reports/{Uri.EscapeDataString(fileName)}";

    private static string BuildFileName(string extension, DateTimeOffset generatedAt, bool _)
    {
        var stamp = generatedAt.ToUniversalTime().ToString("yyyyMMdd-HHmmss'Z'", CultureInfo.InvariantCulture);
        var unique = Guid.NewGuid().ToString("N")[..6];
        return $"jobhunter-{stamp}-{unique}{extension}";
    }
}
