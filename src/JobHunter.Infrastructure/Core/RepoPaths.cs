namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Resuelve las rutas de datos del repositorio. La carpeta de datos se determina, en orden:
/// <list type="number">
///   <item>override explícito para tests (<see cref="UseDataDirectory"/>);</item>
///   <item>variable de entorno <c>JOBHUNTER_DATA_DIR</c>;</item>
///   <item>subiendo directorios desde el directorio actual y desde <see cref="AppContext.BaseDirectory"/>
///   hasta encontrar <c>JobHunter.slnx</c>, y usando <c>&lt;root&gt;/data</c>;</item>
///   <item>como último recurso, <c>&lt;directorio actual&gt;/data</c>.</item>
/// </list>
/// Funciona tanto si el proceso corre desde la raíz del repo como desde <c>bin/Debug/net10.0</c>.
/// </summary>
public static class RepoPaths
{
    /// <summary>Nombre del archivo de solución que marca la raíz del repositorio.</summary>
    public const string SolutionFileName = "JobHunter.slnx";

    /// <summary>Variable de entorno que fuerza la carpeta de datos.</summary>
    public const string DataDirectoryVariable = "JOBHUNTER_DATA_DIR";

    private const string DataFolderName = "data";
    private const string ReportsFolderName = "reports";
    private const string DatabaseFileName = "jobs.db";

    private static readonly object Gate = new();
    private static string? _overrideDataDirectory;
    private static string? _cachedDataDirectory;

    /// <summary>Carpeta de datos (<c>&lt;root&gt;/data</c>). Se crea si no existe.</summary>
    public static string Data => EnsureDirectory(ResolveDataDirectory());

    /// <summary>Carpeta de reportes generados (<c>&lt;root&gt;/data/reports</c>). Se crea si no existe.</summary>
    public static string Reports => EnsureDirectory(Path.Combine(Data, ReportsFolderName));

    /// <summary>Archivo SQLite con los avisos persistidos (<c>&lt;root&gt;/data/jobs.db</c>).</summary>
    public static string DbFile => Path.Combine(Data, DatabaseFileName);

    /// <summary>Raíz del repositorio (donde vive <c>JobHunter.slnx</c>), o <c>null</c> si no se encontró.</summary>
    public static string? Root => FindRoot(Directory.GetCurrentDirectory()) ?? FindRoot(AppContext.BaseDirectory);

    /// <summary>
    /// Fuerza la carpeta de datos. Pensado para tests: pasar <c>null</c> para volver al
    /// comportamiento por defecto (env var + búsqueda del slnx).
    /// </summary>
    public static void UseDataDirectory(string? dataDirectory)
    {
        lock (Gate)
        {
            _overrideDataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? null : Path.GetFullPath(dataDirectory);
            _cachedDataDirectory = null;
        }
    }

    /// <summary>Descarta la carpeta de datos cacheada. Útil si cambia <c>JOBHUNTER_DATA_DIR</c> en runtime.</summary>
    public static void ResetCache()
    {
        lock (Gate)
        {
            _cachedDataDirectory = null;
        }
    }

    /// <summary>Sube directorios desde <paramref name="startDirectory"/> buscando <c>JobHunter.slnx</c>.</summary>
    public static string? FindRoot(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
            return null;

        string? current;
        try
        {
            current = Path.GetFullPath(startDirectory);
        }
        catch (Exception)
        {
            return null;
        }

        while (current is not null)
        {
            if (File.Exists(Path.Combine(current, SolutionFileName)))
                return current;

            current = Directory.GetParent(current)?.FullName;
        }

        return null;
    }

    private static string ResolveDataDirectory()
    {
        var overridden = _overrideDataDirectory;
        if (overridden is not null)
            return overridden;

        lock (Gate)
        {
            if (_cachedDataDirectory is not null)
                return _cachedDataDirectory;

            var fromEnvironment = Environment.GetEnvironmentVariable(DataDirectoryVariable);
            if (!string.IsNullOrWhiteSpace(fromEnvironment))
            {
                _cachedDataDirectory = Path.GetFullPath(fromEnvironment.Trim());
                return _cachedDataDirectory;
            }

            var root = FindRoot(Directory.GetCurrentDirectory()) ?? FindRoot(AppContext.BaseDirectory);
            _cachedDataDirectory = root is not null
                ? Path.Combine(root, DataFolderName)
                : Path.Combine(Path.GetFullPath(Directory.GetCurrentDirectory()), DataFolderName);

            return _cachedDataDirectory;
        }
    }

    private static string EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
