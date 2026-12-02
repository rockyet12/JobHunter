namespace JobHunter.Web.Storage;

/// <summary>
/// Resolución de rutas de datos del repositorio.
/// Reglas (idénticas al contrato del proyecto):
///  1. Si existe la variable de entorno <c>JOBHUNTER_DATA_DIR</c>, se usa tal cual.
///  2. Si no, se sube desde el directorio de la aplicación hasta encontrar <c>JobHunter.slnx</c>
///     y se usa <c>&lt;raíz&gt;/data</c>.
/// </summary>
public static class RepoLocations
{
    public const string DataDirEnvVar = "JOBHUNTER_DATA_DIR";
    public const string EvidenceDirEnvVar = "JOBHUNTER_EVIDENCE_DIR";

    private const string SolutionFileName = "JobHunter.slnx";

    /// <summary>Raíz del repositorio (donde vive JobHunter.slnx).</summary>
    public static string ResolveRepoRoot()
    {
        var probe = FindSolutionRoot();
        return probe ?? Directory.GetCurrentDirectory();
    }

    /// <summary>Directorio <c>data/</c>, respetando <c>JOBHUNTER_DATA_DIR</c>.</summary>
    public static string ResolveDataDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);

        return Path.Combine(ResolveRepoRoot(), "data");
    }

    /// <summary>Directorio donde se escriben los reportes (<c>data/reports</c>).</summary>
    public static string ResolveReportsDirectory() =>
        Path.Combine(ResolveDataDirectory(), "reports");

    /// <summary>
    /// Directorio opcional con evidencia del portfolio (capturas de proyectos).
    /// Se sirve en <c>/evidence</c> sólo si existe.
    /// </summary>
    public static string ResolveEvidenceDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable(EvidenceDirEnvVar);
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);

        return Path.Combine(ResolveDataDirectory(), "evidence");
    }

    /// <summary>
    /// Convierte una ruta absoluta en una ruta relativa a la raíz del repo con separadores '/'.
    /// Si el archivo vive fuera del repo, cae a <c>reports/&lt;archivo&gt;</c>.
    /// </summary>
    public static string ToRepoRelativePath(string absolutePath)
    {
        var root = ResolveRepoRoot();
        try
        {
            var relative = Path.GetRelativePath(root, absolutePath);
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                return "reports/" + Path.GetFileName(absolutePath);

            return relative.Replace('\\', '/');
        }
        catch (ArgumentException)
        {
            return "reports/" + Path.GetFileName(absolutePath);
        }
    }

    private static string? FindSolutionRoot()
    {
        foreach (var start in CandidateStarts())
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, SolutionFileName)))
                    return dir.FullName;

                dir = dir.Parent;
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateStarts()
    {
        yield return AppContext.BaseDirectory;

        var contentRoot = Directory.GetCurrentDirectory();
        if (!string.Equals(contentRoot, AppContext.BaseDirectory, StringComparison.Ordinal))
            yield return contentRoot;
    }
}
