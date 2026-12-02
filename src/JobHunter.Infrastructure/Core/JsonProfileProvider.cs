using System.Text.Json;
using System.Text.Json.Serialization;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>Opciones de serialización compartidas por el perfil y los reportes.</summary>
public static class JobHunterJson
{
    /// <summary>
    /// camelCase, enums como string y coincidencia exacta de nombres (el JSON debe respetar
    /// el contrato: <c>skillGroups</c>, <c>yearsExperience</c>, …).
    /// </summary>
    public static JsonSerializerOptions Contract { get; } = CreateContract();

    /// <summary>Variante tolerante a mayúsculas/minúsculas, para entradas escritas a mano.</summary>
    public static JsonSerializerOptions Relaxed { get; } = CreateRelaxed();

    private static JsonSerializerOptions CreateContract()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        return options;
    }

    private static JsonSerializerOptions CreateRelaxed()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        return options;
    }
}

/// <summary>
/// Lee <c>&lt;data&gt;/profile.json</c> (generado por <c>tools/profile.mjs</c>) y lo cachea en memoria.
/// Si el archivo no existe devuelve <c>null</c>: no lanza, el llamador decide qué hacer.
/// </summary>
public sealed class JsonProfileProvider : IProfileProvider
{
    private readonly string _profilePath;
    private readonly JsonSerializerOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CandidateProfile? _cached;
    private bool _loaded;

    public JsonProfileProvider()
        : this(null, null)
    {
    }

    public JsonProfileProvider(string? profilePath, JsonSerializerOptions? options = null)
    {
        _profilePath = string.IsNullOrWhiteSpace(profilePath)
            ? Path.Combine(RepoPaths.Data, "profile.json")
            : Path.GetFullPath(profilePath);
        _options = options ?? JobHunterJson.Contract;
    }

    /// <summary>Ruta resuelta del archivo de perfil.</summary>
    public string ProfilePath => _profilePath;

    public string Describe() => _profilePath;

    public async Task<CandidateProfile?> LoadAsync(CancellationToken ct = default)
    {
        if (_loaded)
            return _cached;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded)
                return _cached;

            _cached = await ReadAsync(ct).ConfigureAwait(false);
            _loaded = true;
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Olvida el perfil cacheado (por ejemplo, después de regenerar profile.json).</summary>
    public void Invalidate()
    {
        _cached = null;
        _loaded = false;
    }

    private async Task<CandidateProfile?> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_profilePath))
            return null;

        await using var stream = new FileStream(
            _profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);

        try
        {
            return await JsonSerializer.DeserializeAsync<CandidateProfile>(stream, _options, ct)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"El perfil '{_profilePath}' no respeta el contrato de CandidateProfile: {ex.Message}", ex);
        }
    }
}
