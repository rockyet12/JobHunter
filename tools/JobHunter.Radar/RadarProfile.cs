using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Radar;

/// <summary>
/// Arma el perfil de entrada para el radar: el JSON del portfolio más la evidencia de
/// GitHub/LinkedIn, si existe. Es la misma composición que usa la API, pero acá se arma a mano
/// porque el radar corre fuera del contenedor de dependencias.
/// </summary>
public static class RadarProfile
{
    /// <summary>
    /// Carga el perfil y le fusiona la evidencia. Devuelve <c>null</c> si no hay perfil:
    /// el radar no puede puntuar sin él y prefiere fallar con un mensaje claro.
    /// </summary>
    public static async Task<CandidateProfile?> LoadAsync(
        string dataDirectory,
        IReadOnlyList<IProfileEnricher> enrichers,
        CancellationToken ct = default)
    {
        var provider = new JsonProfileProvider(Path.Combine(dataDirectory, "profile.json"));
        var profile = await provider.LoadAsync(ct).ConfigureAwait(false);
        if (profile is null) return null;

        foreach (var enricher in enrichers)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                profile = await enricher.EnrichAsync(profile, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // La evidencia es opcional: si un enricher falla, seguimos con el perfil base.
            }
        }

        return profile;
    }
}
