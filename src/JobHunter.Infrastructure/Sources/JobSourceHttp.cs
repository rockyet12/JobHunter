using System.Globalization;
using System.Net;
using System.Text.Json;
using JobHunter.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobHunter.Infrastructure.Sources;

/// <summary>
/// Cliente HTTP compartido por todas las fuentes.
/// Un único <see cref="HttpClient"/> estático (sin IHttpClientFactory: no agrega dependencias y
/// la conexión se reutiliza entre corridas), timeout de 20s, User-Agent propio de JobHunter,
/// <c>Accept: application/json</c>, rate limiting suave por fuente y reintentos con backoff
/// solamente ante errores 5xx y timeouts (máximo 2 intentos extra).
/// Nunca lanza por fallas de red/parseo: loguea y devuelve <c>null</c> para que la UI no se rompa.
/// </summary>
public sealed class JobSourceHttp
{
    /// <summary>Timeout por request (~20s).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Delay mínimo entre dos requests consecutivos a la misma fuente.</summary>
    public static readonly TimeSpan MinRequestGap = TimeSpan.FromMilliseconds(700);

    private const int MaxAttempts = 3; // 1 intento + 2 reintentos

    private static readonly HttpClient Client = CreateClient();

    private readonly string _sourceName;
    private readonly JobSourceOptions _options;
    private readonly ILogger _logger;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;

    public JobSourceHttp(string sourceName, JobSourceOptions options, ILogger? logger = null)
    {
        _sourceName = sourceName;
        _options = options ?? new JobSourceOptions();
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>User-Agent configurable de JobHunter.</summary>
    public string UserAgent =>
        string.IsNullOrWhiteSpace(_options.UserAgent) ? "JobHunter/1.0" : _options.UserAgent.Trim();

    /// <summary>
    /// GET + parseo a <see cref="JsonDocument"/>. Devuelve <c>null</c> ante cualquier falla
    /// (red, timeout, 4xx/5xx persistente, JSON inválido) y deja el detalle en el log.
    /// El llamador es responsable de liberar el documento.
    /// </summary>
    public Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct = default) =>
        GetJsonAsync(url, userAgentOverride: null, ct);

    /// <summary>
    /// Igual que <see cref="GetJsonAsync(string, CancellationToken)"/> pero permitiendo
    /// sobrescribir el User-Agent (RemoteOK exige uno de navegador).
    /// </summary>
    public async Task<JsonDocument?> GetJsonAsync(
        string url,
        string? userAgentOverride,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            _logger.LogWarning("{Source}: URL inválida '{Url}'.", _sourceName, url);
            return null;
        }

        var userAgent = string.IsNullOrWhiteSpace(userAgentOverride) ? UserAgent : userAgentOverride;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            await WaitTurnAsync(ct).ConfigureAwait(false);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");

                using var response = await Client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    return await JsonDocument
                        .ParseAsync(stream, DocumentOptions, ct)
                        .ConfigureAwait(false);
                }

                if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                {
                    _logger.LogWarning(
                        "{Source}: GET {Url} devolvió {Status} (intento {Attempt}/{Max}); reintento con backoff.",
                        _sourceName, Redact(uri), (int)response.StatusCode, attempt, MaxAttempts);
                    await BackoffAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                _logger.LogWarning(
                    "{Source}: GET {Url} devolvió {Status}; se devuelve lista vacía.",
                    _sourceName, Redact(uri), (int)response.StatusCode);
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // cancelación del llamador: no es un error de la fuente
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
            {
                var timeout = ex is OperationCanceledException or TaskCanceledException;
                if (attempt < MaxAttempts)
                {
                    _logger.LogWarning(
                        "{Source}: {Kind} al consultar {Url} (intento {Attempt}/{Max}); reintento con backoff. {Error}",
                        _sourceName, timeout ? "timeout" : "error de red", Redact(uri), attempt, MaxAttempts, ex.Message);
                    await BackoffAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                _logger.LogWarning(
                    ex, "{Source}: fallo definitivo al consultar {Url}; se devuelve lista vacía.",
                    _sourceName, Redact(uri));
                return null;
            }
        }

        return null;
    }

    /// <summary>Descarga el cuerpo como texto (para endpoints que devuelven JSON con raíz escalar o payloads raros).</summary>
    public async Task<string?> GetStringAsync(string url, string? userAgentOverride, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(url, userAgentOverride, ct).ConfigureAwait(false);
        return doc?.RootElement.GetRawText();
    }

    private static bool IsTransient(HttpStatusCode status) => (int)status >= 500 || status == HttpStatusCode.RequestTimeout;

    private async Task BackoffAsync(int attempt, CancellationToken ct)
    {
        // 400ms, 1200ms (+ jitter chico para no sincronizar reintentos).
        var delay = TimeSpan.FromMilliseconds(400 * Math.Pow(3, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 150));
        await Task.Delay(delay, ct).ConfigureAwait(false);
    }

    private async Task WaitTurnAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var since = DateTimeOffset.UtcNow - _lastRequestAt;
            if (since < MinRequestGap)
                await Task.Delay(MinRequestGap - since, ct).ConfigureAwait(false);
            _lastRequestAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>No logueamos query strings largas (cursores) completas.</summary>
    private static string Redact(Uri uri) =>
        uri.GetLeftPart(UriPartial.Path) + (string.IsNullOrEmpty(uri.Query) ? "" : "?…");

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };

        return new HttpClient(handler, disposeHandler: false)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = 32 * 1024 * 1024
        };
    }
}

/// <summary>Helpers de texto compartidos por las fuentes (recorte de descripciones).</summary>
public static class SourceText
{
    /// <summary>Tope de descripción almacenada: alcanza para clasificar y para la UI sin inflar la base.</summary>
    public const int MaxDescriptionChars = 12000;

    public static string? Truncate(string? text, int max = MaxDescriptionChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd();
    }
}

/// <summary>Construcción estable de identificadores para deduplicar entre corridas.</summary>
public static class SourceIds
{
    /// <summary>Id canónico: <c>"{Source}:{ExternalId}"</c> en minúsculas e invariante.</summary>
    public static string Create(string source, string externalId) =>
        $"{source.Trim()}:{externalId.Trim()}".ToLowerInvariant();
}

/// <summary>
/// Lectura defensiva de JSON (JsonDocument + TryGetProperty). Nunca asume que un campo existe,
/// ni que tiene el tipo esperado: ante cualquier duda devuelve <c>null</c>/lista vacía.
/// </summary>
public static class JsonSafe
{
    public static bool TryGetProperty(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        if (parent.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(name)) return false;
        if (parent.TryGetProperty(name, out value)) return true;

        foreach (var property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    /// <summary>Propiedad anidada por ruta: <c>GetPath(root, "a", "b")</c>.</summary>
    public static bool TryGetPath(JsonElement parent, out JsonElement value, params string[] path)
    {
        value = parent;
        foreach (var segment in path)
        {
            if (!TryGetProperty(value, segment, out var next)) return false;
            value = next;
        }
        return true;
    }

    public static string? GetString(this JsonElement parent, string name)
    {
        if (!TryGetProperty(parent, name, out var value)) return null;
        return AsString(value);
    }

    /// <summary>Propiedad anidada como elemento, o <c>null</c> si no existe o no es objeto.</summary>
    public static JsonElement? GetPropertyOrNull(this JsonElement parent, string name) =>
        TryGetProperty(parent, name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    public static string? AsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => NullIfBlank(value.GetString()),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    public static decimal? GetDecimal(this JsonElement parent, string name) =>
        TryGetProperty(parent, name, out var value) ? AsDecimal(value) : null;

    public static decimal? AsDecimal(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return value.TryGetDecimal(out var number) ? number : null;

        if (value.ValueKind == JsonValueKind.String &&
            decimal.TryParse(value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
            return parsed;

        return null;
    }

    public static int? GetInt(this JsonElement parent, string name)
    {
        var number = parent.GetDecimal(name);
        if (number is null || number < int.MinValue || number > int.MaxValue) return null;
        return (int)decimal.Truncate(number.Value);
    }

    public static bool? GetBool(this JsonElement parent, string name)
    {
        if (!TryGetProperty(parent, name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : null,
            JsonValueKind.Number => value.TryGetDecimal(out var n) ? n != 0 : null,
            _ => null
        };
    }

    /// <summary>Acepta un string suelto o un array de strings; siempre devuelve lista (posiblemente vacía).</summary>
    public static IReadOnlyList<string> GetStrings(this JsonElement parent, string name)
    {
        if (!TryGetProperty(parent, name, out var value)) return [];
        return AsStrings(value);
    }

    public static IReadOnlyList<string> AsStrings(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                var list = new List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    var text = AsString(item);
                    if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
                }
                return list;
            case JsonValueKind.String:
                var single = NullIfBlank(value.GetString());
                return single is null ? [] : [single.Trim()];
            default:
                return [];
        }
    }

    /// <summary>Fecha: acepta epoch unix (segundos, número o string numérico) o ISO-8601 (con o sin offset, se asume UTC).</summary>
    public static DateTimeOffset? GetDate(this JsonElement parent, string name) =>
        TryGetProperty(parent, name, out var value) ? AsDate(value) : null;

    public static DateTimeOffset? AsDate(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.TryGetDouble(out var unix) ? FromUnixSeconds(unix) : null;

            case JsonValueKind.String:
                var raw = value.GetString();
                if (string.IsNullOrWhiteSpace(raw)) return null;
                raw = raw.Trim();

                // epoch en string ("1796174920"): sólo si parece un timestamp, no un año.
                if (raw.Length >= 9 &&
                    long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
                    return FromUnixSeconds(epoch);

                if (DateTimeOffset.TryParse(
                        raw,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var iso))
                    return iso;

                return null;

            default:
                return null;
        }
    }

    private static DateTimeOffset? FromUnixSeconds(double seconds)
    {
        // Rango razonable: 2001-09-09 .. 2100-01-01. Fuera de eso, dato inservible.
        if (double.IsNaN(seconds) || seconds < 1_000_000_000d || seconds > 4_102_444_800d) return null;
        return DateTimeOffset.FromUnixTimeSeconds((long)seconds);
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Itera <c>jobs[]</c> (o cualquier array) devolviendo sólo objetos, sin explotar si falta.</summary>
    public static IEnumerable<JsonElement> GetObjectItems(this JsonElement parent, string name)
    {
        if (!TryGetProperty(parent, name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];

        return Enumerate(value);
    }

    public static IEnumerable<JsonElement> Enumerate(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray()
            : [];

    /// <summary>Une varios strings en un solo blob de texto para clasificar (ignora vacíos).</summary>
    public static string Join(string? separator, params string?[] parts) =>
        string.Join(separator ?? " ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
}
