namespace JobHunter.Domain;

/// <summary>
/// Evidencia de un repositorio de GitHub tal como la publica la API pública (<c>/users/{login}/repos</c>).
/// Sólo se guardan datos que existen en la respuesta: lo ausente queda <c>null</c>, nunca inventado.
/// </summary>
public sealed record RepositoryEvidence(
    string Name,
    string Url,
    string? Description,
    IReadOnlyList<string> Languages,
    int Stars,
    bool IsFork,
    DateTimeOffset? PushedAt);

/// <summary>
/// Foto de la actividad de GitHub del candidato, generada por <c>tools/github.mjs</c> en
/// <c>data/github.json</c>. Serializada con <c>JobHunterJson.Contract</c> (camelCase).
/// </summary>
public sealed record GitHubSnapshot(
    string Login,
    string Url,
    IReadOnlyList<RepositoryEvidence> Repositories,
    IReadOnlyDictionary<string, int> Languages,
    DateTimeOffset FetchedAt);

/// <summary>
/// Foto del perfil de LinkedIn, generada por <c>tools/linkedin.mjs</c> desde un export local del
/// candidato en <c>data/linkedin.json</c>. Sólo datos declarados por el candidato: no se scrapea.
/// </summary>
public sealed record LinkedInSnapshot(
    string Url,
    string? Headline,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Positions,
    DateTimeOffset? UpdatedAt);
