using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Envuelve al proveedor de perfil y le fusiona la evidencia externa (GitHub, LinkedIn) antes de
/// entregarlo. Es el único punto de enriquecimiento: así <c>/api/profile</c>, <c>/api/health</c> y
/// la búsqueda ven exactamente el mismo perfil.
///
/// Un enricher que falla no rompe la carga: se saltea y el perfil queda como estaba.
/// </summary>
public sealed class EnrichedProfileProvider(
    IProfileProvider inner,
    IEnumerable<IProfileEnricher> enrichers) : IProfileProvider
{
    public string Describe() => inner.Describe();

    public async Task<CandidateProfile?> LoadAsync(CancellationToken ct = default)
    {
        var profile = await inner.LoadAsync(ct).ConfigureAwait(false);
        if (profile is null) return null;

        foreach (var enricher in enrichers)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                profile = await enricher.EnrichAsync(profile, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Evidencia opcional: si falla, se sigue con el perfil sin esa foto.
            }
        }

        return profile;
    }
}
