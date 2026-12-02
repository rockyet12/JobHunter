using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Lee un archivo JSON de evidencia (GitHub, LinkedIn) y lo cachea en memoria hasta que el archivo
/// cambia. Relee sólo si cambió el tamaño o la fecha de escritura, así una búsqueda no vuelve a
/// parsear el mismo archivo. Nunca lanza: archivo ausente, ilegible o corrupto ⇒ <c>null</c>.
/// </summary>
internal sealed class EvidenceFile<T> where T : class
{
    private readonly string _path;
    private readonly JsonSerializerOptions _options;
    private readonly object _gate = new();
    private (long Ticks, long Length)? _signature;
    private T? _value;
    private bool _loaded;

    public EvidenceFile(string path, JsonSerializerOptions options)
    {
        _path = System.IO.Path.GetFullPath(path);
        _options = options;
    }

    /// <summary>Ruta resuelta del archivo de evidencia.</summary>
    public string FilePath => _path;

    /// <summary>Contenido deserializado, o <c>null</c> si no existe o no respeta el contrato.</summary>
    public T? Get()
    {
        lock (_gate)
        {
            var signature = CurrentSignature();
            if (_loaded && signature == _signature)
                return _value;

            _signature = signature;
            _value = signature is null ? null : Read();
            _loaded = true;
            return _value;
        }
    }

    /// <summary>Descarta lo cacheado (después de regenerar el JSON, por ejemplo).</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _loaded = false;
            _value = null;
            _signature = null;
        }
    }

    private (long Ticks, long Length)? CurrentSignature()
    {
        var info = new FileInfo(_path);
        if (!info.Exists) return null;

        try
        {
            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private T? Read()
    {
        try
        {
            using var stream = new FileStream(
                _path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.SequentialScan);

            return JsonSerializer.Deserialize<T>(stream, _options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException
                                      or UnauthorizedAccessException or ArgumentException)
        {
            // Evidencia rota: la búsqueda sigue sin ella, nunca se rompe.
            return null;
        }
    }
}

/// <summary>
/// Suma la actividad de GitHub al perfil del portfolio. Lee <c>&lt;data&gt;/github.json</c>
/// (generado por <c>tools/github.mjs</c>) con el contrato camelCase de <see cref="GitHubSnapshot"/>.
/// Si el archivo no existe, está corrupto o no tiene login, devuelve el MISMO perfil sin lanzar.
/// </summary>
public sealed class GitHubEnricher : IProfileEnricher
{
    private readonly EvidenceFile<GitHubSnapshot> _file;

    public GitHubEnricher()
        : this(null, null)
    {
    }

    /// <param name="snapshotPath">Ruta alternativa del JSON (tests); por defecto <c>&lt;data&gt;/github.json</c>.</param>
    /// <param name="options">Opciones de deserialización; por defecto <see cref="JobHunterJson.Contract"/>.</param>
    public GitHubEnricher(string? snapshotPath, JsonSerializerOptions? options = null)
    {
        var path = string.IsNullOrWhiteSpace(snapshotPath)
            ? Path.Combine(RepoPaths.Data, "github.json")
            : snapshotPath;

        _file = new EvidenceFile<GitHubSnapshot>(path, options ?? JobHunterJson.Contract);
    }

    public string Name => "GitHub";

    /// <summary>Ruta resuelta del archivo de evidencia.</summary>
    public string SnapshotPath => _file.FilePath;

    /// <summary>Olvida el snapshot cacheado (después de correr <c>tools/github.mjs</c>).</summary>
    public void Invalidate() => _file.Invalidate();

    public Task<CandidateProfile> EnrichAsync(CandidateProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ct.ThrowIfCancellationRequested();

        var snapshot = _file.Get();

        // Sin login no hay evidencia válida: se devuelve el perfil tal cual.
        if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Login))
            return Task.FromResult(profile);

        var languages = MergeLanguages(profile.Languages, snapshot.Languages?.Keys ?? []);

        return Task.FromResult(new CandidateProfile
        {
            Name = profile.Name,
            Headline = profile.Headline,
            Location = profile.Location,
            TimeZoneId = profile.TimeZoneId,
            UtcOffsetMinutes = profile.UtcOffsetMinutes,
            YearsExperience = profile.YearsExperience,
            SkillGroups = profile.SkillGroups,
            Projects = profile.Projects,
            PreferredTitles = profile.PreferredTitles,
            Availability = profile.Availability,
            Languages = languages,
            GitHub = snapshot,
            LinkedIn = profile.LinkedIn
        });
    }

    /// <summary>
    /// Suma a <see cref="CandidateProfile.Languages"/> los lenguajes de GitHub que falten.
    /// Nunca toca <see cref="CandidateProfile.SkillGroups"/>: eso alteraría el scoring.
    /// </summary>
    private static IReadOnlyList<string> MergeLanguages(
        IReadOnlyList<string> existing, IEnumerable<string> incoming)
    {
        var result = existing is null ? new List<string>() : [.. existing];
        var known = new HashSet<string>(result.Select(BaseName), StringComparer.OrdinalIgnoreCase);

        foreach (var language in incoming)
        {
            var value = language?.Trim() ?? string.Empty;
            if (value.Length == 0) continue;
            if (!known.Add(value)) continue;
            result.Add(value);
        }

        return result;
    }

    /// <summary>"Español (Nativo)" → "Español": compara por el nombre base para no duplicar.</summary>
    private static string BaseName(string value)
    {
        var text = value?.Trim() ?? string.Empty;
        var index = text.IndexOf(" (", StringComparison.Ordinal);
        return index > 0 ? text[..index].Trim() : text;
    }
}
