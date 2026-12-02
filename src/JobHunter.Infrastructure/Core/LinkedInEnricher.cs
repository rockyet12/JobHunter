using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Suma el perfil de LinkedIn al del portfolio. LinkedIn no se scrapea: lee
/// <c>&lt;data&gt;/linkedin.json</c>, generado por <c>tools/linkedin.mjs</c> desde el export oficial
/// del candidato, con el contrato camelCase de <see cref="LinkedInSnapshot"/>.
/// Si el archivo no existe, está corrupto o no tiene URL, devuelve el MISMO perfil sin lanzar.
/// </summary>
public sealed class LinkedInEnricher : IProfileEnricher
{
    private readonly EvidenceFile<LinkedInSnapshot> _file;

    public LinkedInEnricher()
        : this(null, null)
    {
    }

    /// <param name="snapshotPath">Ruta alternativa del JSON (tests); por defecto <c>&lt;data&gt;/linkedin.json</c>.</param>
    /// <param name="options">Opciones de deserialización; por defecto <see cref="JobHunterJson.Contract"/>.</param>
    public LinkedInEnricher(string? snapshotPath, JsonSerializerOptions? options = null)
    {
        var path = string.IsNullOrWhiteSpace(snapshotPath)
            ? Path.Combine(RepoPaths.Data, "linkedin.json")
            : snapshotPath;

        _file = new EvidenceFile<LinkedInSnapshot>(path, options ?? JobHunterJson.Contract);
    }

    public string Name => "LinkedIn";

    /// <summary>Ruta resuelta del archivo de evidencia.</summary>
    public string SnapshotPath => _file.FilePath;

    /// <summary>Olvida el snapshot cacheado (después de correr <c>tools/linkedin.mjs</c>).</summary>
    public void Invalidate() => _file.Invalidate();

    public Task<CandidateProfile> EnrichAsync(CandidateProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ct.ThrowIfCancellationRequested();

        var snapshot = _file.Get();

        // Sin URL no hay perfil de LinkedIn válido: se devuelve el perfil tal cual.
        if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Url))
            return Task.FromResult(profile);

        return Task.FromResult(new CandidateProfile
        {
            Name = profile.Name,
            Headline = profile.Headline,
            Location = profile.Location,
            TimeZoneId = profile.TimeZoneId,
            UtcOffsetMinutes = profile.UtcOffsetMinutes,
            YearsExperience = profile.YearsExperience,
            // Los SkillGroups no se tocan: son los que puntúan en MatchScorer.
            SkillGroups = profile.SkillGroups,
            Projects = profile.Projects,
            PreferredTitles = profile.PreferredTitles,
            Availability = profile.Availability,
            Languages = MergeSkills(profile, snapshot.Skills),
            GitHub = profile.GitHub,
            LinkedIn = snapshot
        });
    }

    /// <summary>
    /// Suma las skills declaradas en LinkedIn a <see cref="CandidateProfile.Languages"/>, que es la
    /// única lista del perfil que no entra en el scoring. Se saltean las que ya existen (comparadas
    /// por su forma canónica) para no duplicar "React" con "React 19", por ejemplo.
    /// </summary>
    private static IReadOnlyList<string> MergeSkills(CandidateProfile profile, IReadOnlyList<string>? declared)
    {
        var result = profile.Languages is null ? new List<string>() : [.. profile.Languages];

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in profile.AllSkills)
        {
            var key = MatchScorer.Canonicalize(skill);
            if (key.Length > 0) known.Add(key);
        }
        foreach (var language in result)
        {
            var key = MatchScorer.Canonicalize(BaseName(language));
            if (key.Length > 0) known.Add(key);
        }

        foreach (var skill in declared ?? [])
        {
            var value = skill?.Trim() ?? string.Empty;
            if (value.Length == 0) continue;

            var key = MatchScorer.Canonicalize(value);
            if (key.Length == 0) continue;
            if (!known.Add(key)) continue;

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
