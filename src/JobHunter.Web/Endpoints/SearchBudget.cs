namespace JobHunter.Web.Endpoints;

/// <summary>
/// Presupuesto de tiempo para una búsqueda. Se modela como tipo propio porque un
/// <see cref="TimeSpan"/> suelto no se puede registrar por convención en el contenedor.
/// </summary>
public sealed record SearchBudget(TimeSpan Timeout)
{
    /// <summary>Valor seguro: entre 5 segundos y 10 minutos.</summary>
    public static SearchBudget FromSeconds(int seconds) =>
        new(TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 600)));

    public int Seconds => (int)Math.Round(Timeout.TotalSeconds);
}
